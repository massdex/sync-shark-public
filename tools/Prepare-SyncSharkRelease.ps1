#Requires -Version 7.6
param(
    [Parameter(Mandatory=$true)][ValidateSet('Desktop','ExplorerPackage','Stage','Setup','SignedScripts','VerifyOnly','PublicArchive','Publish')][string]$Step,
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
    [Parameter(Mandatory=$true)][string]$BuildRoot,
    [Parameter(Mandatory=$true)][string]$Version,
    [Parameter(Mandatory=$true)][string]$PreviousProductVersion,
    [Parameter(Mandatory=$true)][string]$PreviousTreeSha256,
    [string]$PredecessorReleaseRoot='',
    [string]$PredecessorRuntime='',
    [string]$Arm64PredecessorReleaseRoot='',
    [string]$Arm64PreviousTreeSha256='',
    [ValidateSet('x64','arm64')][string]$Architecture,
    [object]$PublicIdentity, [long]$CiRun, [string]$CiRecords, [string]$ReleaseCommit,
    [string]$Allocation='',
    # Pass the committed HEAD:RELEASES.json array from the local releases checkout.
    [string]$ReleaseRecordJson
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if ($Step -eq 'Publish') {
    if ($Architecture) { throw 'Publication requires both native setups.' }
    . (Join-Path $PSScriptRoot 'public-mirror/Publish-SyncSharkRelease.ps1')
    Publish-SyncSharkRelease $PSBoundParameters
    return
}
# The signer works between these steps. Keep the existing x64 allocation and isolate ARM64 beside it.
if (!$Architecture) {
    foreach ($target in 'x64','arm64') { & $PSCommandPath @PSBoundParameters -Architecture $target }
    return
}
$repo=Split-Path -Parent $PSScriptRoot
$build=[IO.Path]::GetFullPath($BuildRoot)
$commonBuild=$build
if ($Architecture -eq 'arm64') { $build=Join-Path $build 'win-arm64' }
$allocation=if([string]::IsNullOrWhiteSpace($Allocation)){Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'SyncShark\build'}else{[IO.Path]::GetFullPath($Allocation).TrimEnd('\')}
if ($Step -ne 'VerifyOnly') {
    & (Join-Path $PSScriptRoot 'New-SyncSharkSignerIdentity.ps1') -JsonPath (Join-Path $PSScriptRoot 'SyncShark.SignerIdentity.json') -ModulePath (Join-Path $PSScriptRoot 'SyncShark.Release.psm1') -ManagedOutput (Join-Path $PSScriptRoot 'SyncShark.SignerIdentity.cs')
}
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Release.psm1') -Force
. (Join-Path $PSScriptRoot 'SyncShark.ReleaseMetadata.ps1')
if ($Architecture -eq 'arm64' -and ($Arm64PredecessorReleaseRoot -or $Arm64PreviousTreeSha256)) {
    if (!$Arm64PredecessorReleaseRoot -or !$Arm64PreviousTreeSha256) { throw 'Supply both ARM64 predecessor pins.' }
    $PredecessorReleaseRoot=$Arm64PredecessorReleaseRoot
    $PreviousTreeSha256=$Arm64PreviousTreeSha256
}
$metadata=New-SyncSharkReleaseMetadata $Version $SourceCommit $PreviousProductVersion $PreviousTreeSha256
Assert-SyncSharkWithin $allocation $build
if ($Step -eq 'Desktop' -and $Architecture -eq 'arm64') { Assert-SyncSharkOrdinaryTree $commonBuild -RootOnly; [void][IO.Directory]::CreateDirectory($build) }
Assert-SyncSharkOrdinaryTree $build -RootOnly
if ((git -C $repo rev-parse HEAD).Trim() -cne $SourceCommit) { throw 'Source commit changed.' }
git -C $repo diff --quiet HEAD -- Directory.Build.props README.md Installer ExplorerMenu apps src core tests tools
if ($LASTEXITCODE -ne 0) { throw 'Release source is not frozen.' }
if (@(git -C $repo ls-files --others --exclude-standard -- Installer ExplorerMenu apps src core tests tools).Count) { throw 'Uncommitted release source exists.' }
$version=$metadata.Version
$expectedVersion=$version+'+'+$SourceCommit
$release=Join-Path $build ('release-'+$version)
$package=Join-Path $release 'package\signed-candidate'
$manifestPath=Join-Path $release 'package\unsigned-candidate-framework-manifest.json'
$deploy=Join-Path $release 'deploy-scripts'
$publish=Join-Path $build 'publish'
$signerIdentity=Get-SyncSharkSignerIdentity
$publisher=$signerIdentity.roles.publisher
$packageRole=$signerIdentity.roles.package
$thumb=@($publisher.thumbprints)
$subject=$publisher.subject
$spki=@($publisher.spki)
$encoding=[Text.UTF8Encoding]::new($false)
Assert-SyncSharkOrdinaryTree $publish -AllowMissing:($Step -eq 'Desktop')
if ($Step -eq 'Desktop') {
    & (Join-Path $PSScriptRoot 'Publish-SyncSharkDesktop.ps1') -Architecture $Architecture -LayoutBuildRoot $commonBuild -Repository $repo -BuildRoot $build -OutputDirectory $publish -SourceCommit $SourceCommit -Version $version
    return
}
# Read the frozen build's product layout once, including the paths supplied by the house builder.
$names = Get-SyncSharkInstallerNames $commonBuild
$cli = Join-Path $publish $names.CliExecutable
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($cli).ProductVersion -cne $expectedVersion) { throw 'Published CLI revision mismatch.' }
$installedFiles = @($names.InstalledFiles)
$signable = @($names.HostExecutable,$names.CliExecutable,$names.DesktopExecutable,$names.DriveMember)
$runtimeFiles = @($installedFiles | Where-Object { !$_.StartsWith('tools/',[StringComparison]::Ordinal) })
$setupName = Get-SyncSharkSetupName $version $Architecture
$setup = Join-Path $deploy $setupName
function Get-ReleasePredecessor {
    $preparedPredecessor=$null
    if($PredecessorReleaseRoot) {
        $predecessorRelease=[IO.Path]::GetFullPath($PredecessorReleaseRoot)
        Assert-SyncSharkWithin $allocation $predecessorRelease;Assert-SyncSharkOrdinaryTree $predecessorRelease -RootOnly
        $previous=Join-Path $predecessorRelease 'house-stage/app'
        if (![IO.Directory]::Exists($previous)) { $previous=Join-Path $predecessorRelease 'package/signed-candidate' }
        Assert-SyncSharkOrdinaryTree $previous
        $previousInstaller=Join-Path $predecessorRelease 'deploy-scripts\Install-SyncShark.ps1'
        Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $previousInstaller) $thumb $subject $subject $spki
        $reader=[IO.File]::OpenText($previousInstaller)
        try{$line=$reader.ReadLine()}finally{$reader.Dispose()}
        if(-not $line.StartsWith('# SyncSharkUpdateContract: ',[StringComparison]::Ordinal) -or $line.Length -gt $releaseContractLineLimit){throw 'Prepared predecessor contract is missing or oversized.'}
        $preparedPredecessor=$line.Substring(('# SyncSharkUpdateContract: ').Length)|ConvertFrom-Json
        if($preparedPredecessor.product -cne 'Massdex.SyncShark' -or
            ($preparedPredecessor.version+'+'+$preparedPredecessor.sourceRevision) -cne $metadata.PreviousVersion){throw 'Prepared predecessor identity changed.'}
        foreach($member in $preparedPredecessor.runtimeMembers) {
            $path=Join-Path $previous $member.path;Assert-SyncSharkWithin $previous $path
            if((Get-Item -LiteralPath $path).Length -ne $member.bytes -or (Get-SyncSharkSha256 $path) -cne $member.sha256){throw 'Prepared predecessor members differ from the signed contract.'}
        }
    } else {
        $previous=if ($PredecessorRuntime) { [IO.Path]::GetFullPath($PredecessorRuntime) } else { $root = Resolve-SyncSharkProductRoot ''; $app = Join-Path $root 'app'; if ([IO.Directory]::Exists($app)) { $app } else { Get-SyncSharkJunctionTarget (Join-Path $root 'active') } }
        if (!$previous) { throw 'No installed predecessor; specify its exact prepared tree.' }
        Assert-SyncSharkOrdinaryTree $previous
    }
    $previousHost = Join-Path $previous $names.HostExecutable
    if (-not [IO.File]::Exists($previousHost)) { $previousHost=Join-Path $previous 'SyncShark.exe' }
    if([Diagnostics.FileVersionInfo]::GetVersionInfo($previousHost).ProductVersion -cne $metadata.PreviousVersion){throw 'Updater predecessor revision changed.'}
    if((Get-SyncSharkTreeIdentity $previous) -cne $metadata.PreviousTreeSha256){throw 'Predecessor tree differs from the release metadata.'}
    return [pscustomobject]@{Root=$previous;Contract=$preparedPredecessor}
}

$msix = Join-Path $publish 'SyncShark.msix'
if ($Step -in 'ExplorerPackage','Stage','VerifyOnly') {
    . (Join-Path $repo 'ExplorerMenu/Invoke-SyncSharkIdentityPackage.ps1')
    $packageFacts = Read-SyncSharkIdentityContract (Join-Path $repo 'ExplorerMenu/contract.json')
    $explorerDll = Get-SyncSharkExplorerDll $repo $build
    Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $explorerDll) $thumb $subject $subject $spki
    Add-Type -Path (Join-Path $repo 'ExplorerMenu/SyncShark.IdentityPackage.cs')
    $appName = (Get-Content -Raw -LiteralPath (Join-Path $repo 'core/SyncShark.Host/Presentation/desktop-strings.json') | ConvertFrom-Json).AppName
    $template = Join-Path $repo ('ExplorerMenu/' + [SyncSharkIdentityPackage]::ManifestTemplateName)
    if ($Step -eq 'ExplorerPackage') {
        Invoke-SyncSharkIdentityPackage { [SyncSharkIdentityPackage]::Create($msix,(Join-Path $repo 'apps/SyncShark.Desktop/Assets/SyncShark-64.png'),$explorerDll,"$version.0",$build,$packageRole.subject,$appName,$template,$packageFacts,$packageText,$Architecture) }
        return
    }
    [xml]$expectedManifest = Invoke-SyncSharkIdentityPackage { [SyncSharkIdentityPackage]::Manifest("$version.0",$packageRole.subject,$appName,$template,$packageFacts,$packageText,$Architecture) }
    if ($expectedManifest.Package.Identity.Publisher -cne $packageRole.subject) { throw 'Package signer does not match the MSIX identity; signing is blocked.' }
    Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $msix) $packageRole.thumbprints[-1] $packageRole.subject $packageRole.subject $packageRole.spki
    $archive = [IO.Compression.ZipFile]::OpenRead($msix)
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry('AppxManifest.xml').Open())
        try { [xml]$actual = $reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($actual.DocumentElement.OuterXml -cne $expectedManifest.DocumentElement.OuterXml) { throw 'Unexpected MSIX manifest.' }
        foreach ($inputPath in $explorerDll,(Join-Path (Split-Path $explorerDll) $expectedManifest.Package.Applications.Application.Executable)) {
            $stream=$archive.GetEntry([IO.Path]::GetFileName($inputPath)).Open()
            try { if ((Get-FileHash -InputStream $stream).Hash -ine (Get-SyncSharkSha256 $inputPath)) { throw 'Embedded Explorer payload differs from its build input.' } } finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
}
if ($Step -eq 'Stage') {
    $tokens=$null;$parseErrors=$null
    $templateContract=@{product='Massdex.SyncShark';version=$version;sourceRevision=$SourceCommit;previousVersion=$metadata.PreviousVersion}|ConvertTo-Json -Compress
    $rendered=Expand-SyncSharkReleaseTemplate ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Install-SyncShark.ps1.template'))) $metadata $templateContract
    $ast=[Management.Automation.Language.Parser]::ParseInput($rendered,[ref]$tokens,[ref]$parseErrors)
    if($parseErrors.Count){throw 'Release template parsing failed.'}
    $values=@{}
    foreach($variable in @('expectedPreviousVersion','expectedPreviousTreeIdentity')) {
        $assignments=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.AssignmentStatementAst] -and $n.Left -is [Management.Automation.Language.VariableExpressionAst] -and $n.Left.VariablePath.UserPath -ceq $variable},$true))
        if($assignments.Count -ne 1){throw 'The predecessor pin must have exactly one literal assignment.'}
        $right=$assignments[0].Right
        if($right -isnot [Management.Automation.Language.CommandExpressionAst] -or $right.Expression -isnot [Management.Automation.Language.StringConstantExpressionAst]){throw 'The predecessor pin is not a literal string.'}
        $values[$variable]=[string]$right.Expression.Value
    }
    $null=Get-ReleasePredecessor
    if ($values.expectedPreviousVersion -cne $metadata.PreviousVersion -or $values.expectedPreviousTreeIdentity -cne $metadata.PreviousTreeSha256) { throw 'Incorrect installer predecessor pins.' }
    Assert-SyncSharkOrdinaryTree $publish
    Assert-SyncSharkOrdinaryTree $release -AllowMissing
    if (Test-Path -LiteralPath $release) { throw 'Release staging already exists; reconcile its exact state before retry.' }
    foreach ($name in $signable) {
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publish $name)).ProductVersion -cne $expectedVersion) {
            throw ('Published version/source mismatch: '+$name)
        }
    }
    $members = $runtimeFiles
    $published = @(Get-ChildItem -LiteralPath $publish -File -Recurse -Force | ForEach-Object {
        [IO.Path]::GetRelativePath($publish,$_.FullName).Replace([IO.Path]::DirectorySeparatorChar,'/')
    })
    if (Compare-Object $members $published -CaseSensitive) { throw 'Published runtime differs from InstallerNames.InstalledFiles.' }
    $inputs=@{}
    foreach ($name in $members) {
        $path=Join-Path $publish $name
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw ('Missing published member: '+$name) }
        $inputs[$name]=@{path=$path;sha256=(Get-SyncSharkSha256 $path)}
    }
    [void][IO.Directory]::CreateDirectory($package)
    [void][IO.Directory]::CreateDirectory($deploy)
    foreach ($name in $members) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName((Join-Path $package $name)))
        Copy-Item -LiteralPath $inputs[$name].path -Destination (Join-Path $package $name)
        if ((Get-SyncSharkSha256 (Join-Path $package $name)) -cne $inputs[$name].sha256) { throw 'Staging copy mismatch.' }
    }
    $rows=@(foreach ($name in ($members | Sort-Object)) {
        $path=Join-Path $package $name
        [ordered]@{path=$name;bytes=(Get-Item -LiteralPath $path).Length;sha256=(Get-SyncSharkSha256 $path)}
    })
    [IO.File]::WriteAllText($manifestPath,([ordered]@{schema=1;product='Sync Shark';version=$version;source_commit=$SourceCommit;members=$rows}|ConvertTo-Json -Depth 6),$encoding)
    [ordered]@{step=$Step;release=$release;source_commit=$SourceCommit;manifest_sha256=(Get-SyncSharkSha256 $manifestPath);signable=$signable;members=$rows}|ConvertTo-Json -Depth 6
    return
}

Assert-SyncSharkOrdinaryTree $release
$manifest=Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
if ($manifest.source_commit -cne $SourceCommit -or $manifest.version -cne $version) { throw 'Frozen manifest changed.' }
$signed=@{}
foreach ($name in $signable) { $signed[$name]=Get-SyncSharkSha256 (Join-Path $package $name) }
$manifestHash=Get-SyncSharkSha256 $manifestPath
Assert-SyncSharkExactPackage $package $manifestPath $manifestHash $expectedVersion $signed $thumb $subject $subject $spki '' $false

$stageOutput = Join-Path $release 'house-stage'
$payloadRoot = Join-Path $stageOutput 'app'
$payloadManifest = Join-Path $release 'package/payload-manifest.json'
if ($Step -eq 'Setup') {
    & (Join-Path $PSScriptRoot 'Build-SyncSharkSetup.ps1') -PublishedApp $package -BuildRoot $commonBuild -OutputDirectory $stageOutput -StageOnly
    Assert-SyncSharkOrdinaryTree $payloadRoot
    $rows = @(Get-SyncSharkTreeManifest $payloadRoot)
    if (Compare-Object $installedFiles @($rows.path) -CaseSensitive) { throw 'Staged house payload differs from InstallerNames.InstalledFiles.' }
    foreach ($member in $runtimeFiles) {
        if ((Get-SyncSharkSha256 (Join-Path $payloadRoot $member)) -cne (Get-SyncSharkSha256 (Join-Path $package $member))) { throw "Staging changed a runtime member: $member" }
    }
    if ([IO.File]::Exists($payloadManifest)) { throw 'Refusing to replace a staged payload manifest.' }
    [IO.File]::WriteAllText($payloadManifest,([ordered]@{version=$version;source_commit=$SourceCommit;members=$rows}|ConvertTo-Json -Depth 6),$encoding)
    & (Join-Path $PSScriptRoot 'Build-SyncSharkSetup.ps1') -PublishedApp $package -BuildRoot $commonBuild -OutputDirectory $deploy -Architecture $Architecture
    return
}
$package = $payloadRoot
$manifestPath = $payloadManifest
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.source_commit -cne $SourceCommit -or $manifest.version -cne $version -or (Compare-Object $installedFiles @($manifest.members.path) -CaseSensitive)) { throw 'Staged payload contract differs from the release.' }
$manifestHash=Get-SyncSharkSha256 $manifestPath
Assert-SyncSharkExactPackage $package $manifestPath $manifestHash $expectedVersion $signed $thumb $subject $subject $spki '' $false
if ((Get-SyncSharkSha256 (Join-Path $package 'SyncShark.msix')) -cne (Get-SyncSharkSha256 $msix)) { throw 'Setup MSIX differs from verified package.' }
Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $setup) $thumb $subject $subject $spki
# Bind the actual embedded payload, not just the setup filename or signer.
Add-Type -Path (Join-Path $PSScriptRoot 'ReleaseResources.cs')
$payloadName = "payload-$Architecture.zip"
$resources = @([ReleaseResources]::Read([IO.File]::ReadAllBytes($setup)) | Where-Object Key -like 'payload-*.zip')
if ($resources.Count -ne 1 -or $resources[0].Key -cne $payloadName) { throw 'Unexpected setup payload architecture.' }
$payload = [IO.MemoryStream]::new($resources[0].Value,$false)
$zip = [IO.Compression.ZipArchive]::new($payload,[IO.Compression.ZipArchiveMode]::Read)
try {
    $remaining = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($member in $manifest.members) { $remaining.Add($member.path,$member.sha256) }
    foreach ($entry in $zip.Entries) {
        if (!$entry.Name) { continue }
        $name = $entry.FullName.Replace([IO.Path]::DirectorySeparatorChar,'/'); $source=$entry.Open()
        try { $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($source)).ToLowerInvariant() } finally { $source.Dispose() }
        if (!$remaining.ContainsKey($name) -or $hash -cne $remaining[$name]) { throw "Unexpected setup payload: $name" }; [void]$remaining.Remove($name)
    }
    if ($remaining.Count) { throw 'Incomplete setup payload.' }
} finally { $zip.Dispose(); $payload.Dispose() }
if ($Step -eq 'SignedScripts') {
    foreach ($name in @('Install-SyncShark.ps1','SyncShark.Release.psm1','SyncShark.Registration.psm1')) {
        if (Test-Path -LiteralPath (Join-Path $deploy $name)) { throw 'Generated scripts already exist; do not overwrite or repeat signing.' }
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SyncShark.Release.psm1') -Destination $deploy
    Copy-Item -LiteralPath (Join-Path $payloadRoot 'tools/SyncShark.Registration.psm1') -Destination $deploy
    $contract=[ordered]@{
        product='Massdex.SyncShark';version=$version;sourceRevision=$SourceCommit;architecture=$Architecture
        previousVersion=$metadata.PreviousVersion;previousTreeSha256=$metadata.PreviousTreeSha256
        registrationSha256=(Get-SyncSharkSha256 (Join-Path $deploy 'SyncShark.Registration.psm1'))
        moduleSha256=(Get-SyncSharkSha256 (Join-Path $deploy 'SyncShark.Release.psm1'));manifestSha256=$manifestHash
        signedMembers=$signed; setupSha256=(Get-SyncSharkSha256 $setup); hostExecutable=$names.HostExecutable;cliExecutable=$names.CliExecutable;desktopExecutable=$names.DesktopExecutable;driveMember=$names.DriveMember
        runtimeMembers=@(foreach($member in $manifest.members){$path=Join-Path $package $member.path;
            [ordered]@{path=$member.path;bytes=(Get-Item -LiteralPath $path).Length;sha256=(Get-SyncSharkSha256 $path)}})
    }
    $template=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Install-SyncShark.ps1.template'))
    $generated=Expand-SyncSharkReleaseTemplate $template $metadata ($contract|ConvertTo-Json -Depth 8 -Compress)
    $path=Join-Path $deploy 'Install-SyncShark.ps1'
    [IO.File]::WriteAllText($path,$generated,$encoding)
    $tokens=$null;$errors=$null
    [void][Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
    if ($errors.Count) { throw 'Generated installer script parse failed.' }
    $contract|ConvertTo-Json -Depth 5
    return
}

$scriptPath=Join-Path $deploy 'Install-SyncShark.ps1'
Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $scriptPath) $thumb $subject $subject $spki
# Match the predecessor updater's SyncPublicUpdates.MaxInstallerBytes.
if ((Get-Item -LiteralPath $scriptPath).Length -gt 1MB) { throw 'Signed release script exceeds the update admission limit.' }
$header=Get-Content -LiteralPath $scriptPath -TotalCount 1
$prefix='# SyncSharkUpdateContract: '
if (!$header.StartsWith($prefix,[StringComparison]::Ordinal) -or $header.Length -gt $releaseContractLineLimit) { throw 'Signed release contract is missing or oversized.' }
$contract=$header.Substring($prefix.Length)|ConvertFrom-Json
if ($contract.product -cne 'Massdex.SyncShark' -or $contract.version -cne $version -or $contract.architecture -cne $Architecture -or
    $contract.sourceRevision -cne $SourceCommit -or
    $contract.previousVersion -cne $metadata.PreviousVersion -or $contract.previousTreeSha256 -cne $metadata.PreviousTreeSha256 -or
    $contract.hostExecutable -cne $names.HostExecutable -or $contract.cliExecutable -cne $names.CliExecutable -or $contract.desktopExecutable -cne $names.DesktopExecutable -or $contract.driveMember -cne $names.DriveMember -or
    $contract.manifestSha256 -cne $manifestHash -or
    $contract.registrationSha256 -cne (Get-SyncSharkSha256 (Join-Path $deploy 'SyncShark.Registration.psm1')) -or
    $contract.moduleSha256 -cne (Get-SyncSharkSha256 (Join-Path $deploy 'SyncShark.Release.psm1'))) {
    throw 'Signed release contract no longer binds this exact package and predecessor.'
}
$contractHashes=Get-SyncSharkSignedMemberHashes $contract
if ($contractHashes.Count -ne $signable.Count) { throw 'Signed release contract omits a required signed member.' }
foreach ($member in $signable) {
    if ($contractHashes[$member] -cne $signed[$member]) { throw 'Signed release contract member hash changed.' }
}
if ((Get-SyncSharkSha256 $setup) -cne $contract.setupSha256) { throw 'Setup differs from the signed installer contract.' }
if ($Step -eq 'VerifyOnly') {
    [ordered]@{step=$Step;source_commit=$SourceCommit;installer=$scriptPath;setup_bytes=(Get-Item -LiteralPath $setup).Length;manifest_sha256=$manifestHash}|ConvertTo-Json
    return
}
$archive=Join-Path $release ('SyncShark-v'+$version+"-win-$Architecture.zip")
if (Test-Path -LiteralPath $archive) { throw 'Public archive already exists; verify it rather than overwriting.' }
Add-Type -AssemblyName System.IO.Compression
$stream=[IO.File]::Open($archive,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
try {
    $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
    try {
        $sources=@{ 'package/payload-manifest.json'=$manifestPath }
        foreach ($name in @('Install-SyncShark.ps1','SyncShark.Release.psm1','SyncShark.Registration.psm1')) { $sources['scripts/'+$name]=Join-Path $deploy $name }
        $sources['scripts/'+$setupName]=$setup
        foreach ($member in $manifest.members) { $sources['package/signed-candidate/'+$member.path]=Join-Path $package $member.path }
        foreach ($name in ($sources.Keys|Sort-Object)) {
            $entry=$zip.CreateEntry($name,[IO.Compression.CompressionLevel]::Optimal)
            $destination=$entry.Open();$source=[IO.File]::OpenRead($sources[$name])
            try { $source.CopyTo($destination) } finally { $source.Dispose();$destination.Dispose() }
        }
    } finally { $zip.Dispose() }
    $stream.Flush($true)
} finally { $stream.Dispose() }
[ordered]@{step=$Step;archive=$archive;bytes=(Get-Item -LiteralPath $archive).Length;sha256=(Get-SyncSharkSha256 $archive);installer=(Join-Path $deploy 'Install-SyncShark.ps1')}|ConvertTo-Json
