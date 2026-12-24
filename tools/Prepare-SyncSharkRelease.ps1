# Requires Windows, PowerShell 7.6 or later, git, the .NET 10 SDK, the .NET Framework 4.x C# compiler, and Zig at ZIG_EXE.
# Runs one step of a release for each architecture; the signer works between the steps: Desktop, ExplorerPackage, Stage,
# Setup, VerifyOnly. Publish hands the verified setups to tools/public-mirror/Publish-SyncSharkRelease.ps1.
#Requires -Version 7.6
param(
    [Parameter(Mandatory=$true)][ValidateSet('Desktop','ExplorerPackage','Stage','Setup','VerifyOnly','Publish')][string]$Step,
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
$expectedVersion=$Version+'+'+$SourceCommit
$release=Join-Path $build ('release-'+$Version)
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
$setup = Join-Path $deploy (Get-SyncSharkSetupName $Version $Architecture)
$msix = Join-Path $publish (@($installedFiles | Where-Object { $_.EndsWith('.msix',[StringComparison]::Ordinal) })[0])
$stageOutput = Join-Path $release 'house-stage'
$payloadRoot = Join-Path $stageOutput $names.ProgramFolder
$payloadManifest = Join-Path $release 'package/payload-manifest.json'

# The tree hash given with the release covers every predecessor file; a changed file, version or location is refused.
function Assert-ReleasePredecessor {
    if ($PredecessorReleaseRoot) {
        $predecessorRelease = [IO.Path]::GetFullPath($PredecessorReleaseRoot)
        Assert-SyncSharkWithin $allocation $predecessorRelease
        Assert-SyncSharkOrdinaryTree $predecessorRelease -RootOnly
        $previous = Join-Path $predecessorRelease 'house-stage' $names.ProgramFolder
    } elseif ($PredecessorRuntime) { $previous = [IO.Path]::GetFullPath($PredecessorRuntime) }
    else { throw 'Specify the exact prepared or installed predecessor.' }
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $previous $names.HostExecutable)).ProductVersion -cne $metadata.PreviousVersion) { throw 'Predecessor revision changed.' }
    if ((Get-SyncSharkTreeIdentity $previous) -cne $metadata.PreviousTreeSha256) { throw 'Predecessor tree differs from the release metadata.' }
}

# Creates the unsigned Explorer package, or proves that the signed one holds this build's manifest and files.
function Invoke-ExplorerPackageStep {
    . (Join-Path $repo 'ExplorerMenu/Invoke-SyncSharkIdentityPackage.ps1')
    $packageFacts = Read-SyncSharkIdentityContract (Join-Path $repo 'ExplorerMenu/contract.json')
    $explorerDll = Get-SyncSharkExplorerDll $repo $build
    Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $explorerDll) $thumb $subject $subject $spki
    Add-Type -Path (Join-Path $repo 'ExplorerMenu/SyncShark.IdentityPackage.cs')
    $appName = (Get-Content -Raw -LiteralPath (Join-Path $repo 'core/SyncShark.Host/Presentation/client-strings.json') | ConvertFrom-Json).AppName
    $template = Join-Path $repo ('ExplorerMenu/' + [SyncSharkIdentityPackage]::ManifestTemplateName)
    if ($Step -eq 'ExplorerPackage') {
        [SyncSharkIdentityPackage]::Create($msix,(Join-Path $repo 'apps/SyncShark.Desktop/Assets/SyncShark-64.png'),$explorerDll,"$Version.0",$build,$packageRole.subject,$appName,$template,$packageFacts,$packageText,$Architecture)
        return
    }
    [xml]$expectedManifest = [SyncSharkIdentityPackage]::Manifest("$Version.0",$packageRole.subject,$appName,$template,$packageFacts,$packageText,$Architecture)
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

# Copies the published runtime into a new release folder and records it for the signer.
function Invoke-StageStep {
    Assert-ReleasePredecessor
    Assert-SyncSharkOrdinaryTree $publish
    if (Test-Path -LiteralPath $release) { throw 'Release staging already exists; reconcile its exact state before retry.' }
    foreach ($name in $signable) {
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publish $name)).ProductVersion -cne $expectedVersion) { throw "Published version/source mismatch: $name" }
    }
    $published = @(Get-SyncSharkTreeManifest $publish)
    if (Compare-Object $runtimeFiles @($published.path) -CaseSensitive) { throw 'Published runtime differs from InstallerNames.InstalledFiles.' }
    [void][IO.Directory]::CreateDirectory($package)
    [void][IO.Directory]::CreateDirectory($deploy)
    foreach ($member in $published) {
        $target = Join-Path $package $member.path
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath (Join-Path $publish $member.path) -Destination $target
        if ((Get-SyncSharkSha256 $target) -cne $member.sha256) { throw 'Staging copy mismatch.' }
    }
    [IO.File]::WriteAllText($manifestPath,([ordered]@{version=$Version;source_commit=$SourceCommit;members=$published}|ConvertTo-Json -Depth 6),$encoding)
    [ordered]@{step=$Step;release=$release;source_commit=$SourceCommit;manifest_sha256=(Get-SyncSharkSha256 $manifestPath);signable=$signable;members=$published}|ConvertTo-Json -Depth 6
}

# Proves a folder against its recorded members, the four signed programs and the release version.
function Assert-ReleasePackage([string]$Root, [string]$RecordPath, [string[]]$Members) {
    $record = Get-Content -Raw -LiteralPath $RecordPath | ConvertFrom-Json
    if ($record.source_commit -cne $SourceCommit -or $record.version -cne $Version -or (Compare-Object $Members @($record.members.path) -CaseSensitive)) { throw 'The recorded package differs from the release.' }
    $signed=@{}
    foreach ($name in $signable) { $signed[$name]=Get-SyncSharkSha256 (Join-Path $package $name) }
    Assert-SyncSharkExactPackage $Root $RecordPath (Get-SyncSharkSha256 $RecordPath) $expectedVersion $signed $thumb $subject $subject $spki
}

function Invoke-SetupStep {
    & (Join-Path $PSScriptRoot 'Build-SyncSharkSetup.ps1') -PublishedApp $package -BuildRoot $commonBuild -OutputDirectory $stageOutput -StageOnly
    Assert-SyncSharkOrdinaryTree $payloadRoot
    $rows = @(Get-SyncSharkTreeManifest $payloadRoot)
    if (Compare-Object $installedFiles @($rows.path) -CaseSensitive) { throw 'Staged house payload differs from InstallerNames.InstalledFiles.' }
    foreach ($member in $runtimeFiles) {
        if ((Get-SyncSharkSha256 (Join-Path $payloadRoot $member)) -cne (Get-SyncSharkSha256 (Join-Path $package $member))) { throw "Staging changed a runtime member: $member" }
    }
    if ([IO.File]::Exists($payloadManifest)) { throw 'Refusing to replace a staged payload manifest.' }
    [IO.File]::WriteAllText($payloadManifest,([ordered]@{version=$Version;source_commit=$SourceCommit;members=$rows}|ConvertTo-Json -Depth 6),$encoding)
    & (Join-Path $PSScriptRoot 'Build-SyncSharkSetup.ps1') -PublishedApp $package -BuildRoot $commonBuild -OutputDirectory $deploy -Architecture $Architecture
}

# Binds the payload embedded in the setup itself, not just the setup's name or signer.
function Assert-SetupPayload {
    Add-Type -Path (Join-Path $PSScriptRoot 'ReleaseResources.cs')
    $resources = @([ReleaseResources]::Read([IO.File]::ReadAllBytes($setup)) | Where-Object Key -like 'payload-*.zip')
    if ($resources.Count -ne 1 -or $resources[0].Key -cne "payload-$Architecture.zip") { throw 'Unexpected setup payload architecture.' }
    $payload = [IO.MemoryStream]::new($resources[0].Value,$false)
    $zip = [IO.Compression.ZipArchive]::new($payload,[IO.Compression.ZipArchiveMode]::Read)
    try {
        $remaining = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach ($member in (Get-Content -LiteralPath $payloadManifest -Raw | ConvertFrom-Json).members) { $remaining.Add($member.path,$member.sha256) }
        foreach ($entry in $zip.Entries) {
            if (!$entry.Name) { continue }
            $name = $entry.FullName.Replace([IO.Path]::DirectorySeparatorChar,'/'); $source=$entry.Open()
            try { $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($source)).ToLowerInvariant() } finally { $source.Dispose() }
            if (!$remaining.ContainsKey($name) -or $hash -cne $remaining[$name]) { throw "Unexpected setup payload: $name" }
            [void]$remaining.Remove($name)
        }
        if ($remaining.Count) { throw 'Incomplete setup payload.' }
    } finally { $zip.Dispose(); $payload.Dispose() }
}

if ($Step -in 'ExplorerPackage','Stage','VerifyOnly') { Invoke-ExplorerPackageStep }
if ($Step -eq 'ExplorerPackage') { return }
if ($Step -eq 'Stage') { Invoke-StageStep; return }
Assert-SyncSharkOrdinaryTree $release
Assert-ReleasePackage $package $manifestPath $runtimeFiles
if ($Step -eq 'Setup') { Invoke-SetupStep; return }
Assert-ReleasePackage $payloadRoot $payloadManifest $installedFiles
if ((Get-SyncSharkSha256 (Join-Path $payloadRoot ([IO.Path]::GetFileName($msix)))) -cne (Get-SyncSharkSha256 $msix)) { throw 'Setup MSIX differs from verified package.' }
Assert-SyncSharkSignatureObservation (Get-SyncSharkSignatureObservation $setup) $thumb $subject $subject $spki
Assert-SetupPayload
[ordered]@{step=$Step;source_commit=$SourceCommit;setup=$setup;setup_bytes=(Get-Item -LiteralPath $setup).Length;setup_sha256=(Get-SyncSharkSha256 $setup)
    manifest_sha256=(Get-SyncSharkSha256 $payloadManifest);tree_sha256=(Get-SyncSharkTreeIdentity $payloadRoot)}|ConvertTo-Json
