# Requires Windows with the Windows 10 SDK (mt.exe); runs under Windows PowerShell 5.1+ or pwsh and launches pwsh 7.6+ (Add-Type, .NET 10+) for the package contract.
# Unsigned offline packaging fixture; never registers a package or changes trust.
param([Parameter(Mandatory)][string]$BuildRoot,[Parameter(Mandatory)][string]$Output,[Parameter(Mandatory)][string]$Version,[Parameter(Mandatory)][string]$ManifestTool)
$ErrorActionPreference = 'Stop'
$BuildRoot=[IO.Path]::GetFullPath($BuildRoot); $Output=[IO.Path]::GetFullPath($Output)
Add-Type -Path (Join-Path $PSScriptRoot 'SyncShark.IdentityPackage.cs')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dll = Join-Path $BuildRoot 'desktop-build/native/SyncShark.Explorer.dll'
$roles = (Get-Content -Raw -LiteralPath (Join-Path (Split-Path $PSScriptRoot) 'tools/SyncShark.SignerIdentity.json') | ConvertFrom-Json).roles
$appName = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../core/SyncShark.Host/Presentation/client-strings.json') | ConvertFrom-Json).AppName
. (Join-Path $PSScriptRoot 'Invoke-SyncSharkIdentityPackage.ps1')
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Test-SyncSharkIdentityContract.ps1') -BuildRoot $BuildRoot -Output $Output -Version $Version -Publisher $roles.package.subject -AppName $appName -Dll $dll
if ($LASTEXITCODE) { throw 'Explorer package fixture failed.' }
$zip=[IO.Compression.ZipFile]::OpenRead($Output)
try {
    $stream=$zip.GetEntry('SyncShark.Explorer.dll').Open()
    try { if ((Get-FileHash -InputStream $stream).Hash -cne (Get-FileHash -LiteralPath $dll).Hash) { throw 'Embedded DLL differs.' } } finally { $stream.Dispose() }
    $reader=[IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
    try { [xml]$manifest=$reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($manifest.Package.Identity.Name -cne 'Massdex.SyncShark' -or $manifest.Package.Identity.Publisher -cne $roles.package.subject) { throw 'Manifest does not identify the package signer.' }
    $app=$manifest.Package.Applications.Application
    if ($manifest.Package.Properties.DisplayName -cne $appName -or $app.VisualElements.DisplayName -cne $appName -or $app.SelectSingleNode('.//*[local-name()="SurrogateServer"]').DisplayName -cne $appName) { throw 'Explorer package display name differs from Desktop.' }
    if ($manifest.Package.Identity.Version -ne "$Version.0" -or $app.Executable -cne [SyncSharkIdentityPackage]::LauncherName -or $app.Id -cne 'SyncShark' -or ($app.SelectNodes('.//*[local-name()="ItemType"]').Type -join ',') -cne '*,Directory' -or $app.SelectSingleNode('.//*[local-name()="Class"]').Path -cne 'SyncShark.Explorer.dll') { throw 'Fixture package identity or declarations differ.' }
    if ($manifest.SelectSingleNode('//*[local-name()="AllowExternalContent"]') -or $app.GetAttribute('RuntimeBehavior','http://schemas.microsoft.com/appx/manifest/uap/windows10/10') -cne 'packagedClassicApp') { throw 'COM and application paths must resolve inside a regular desktop package.' }
    $entry=$zip.GetEntry($app.Executable)
    $stream=$entry.Open()
    try { if ((Get-FileHash -InputStream $stream).Hash -cne (Get-FileHash -LiteralPath (Join-Path (Split-Path $dll) $app.Executable)).Hash) { throw 'Embedded activation target differs.' } } finally { $stream.Dispose() }
} finally { $zip.Dispose() }

# Read manifest resource #1 from the built executables without launching either process.
foreach ($exe in 'Sync Shark Desktop.exe','Sync Shark.exe') {
    $path = Join-Path (Split-Path $Output) $exe
    $xml = Join-Path $BuildRoot "$exe.manifest"
    & $ManifestTool -nologo "-inputresource:$path;#1" "-out:$xml"
    if ($LASTEXITCODE) { throw "Cannot read the embedded manifest in $exe." }
    $doc = [xml](Get-Content -Raw -LiteralPath $xml)
    $msix = $doc.DocumentElement.SelectNodes('*[local-name()="msix" and namespace-uri()="urn:schemas-microsoft-com:msix.v1"]')
    if ($msix.Count) { throw 'External Desktop and host must not claim the package identity.' }
}

# Exercise the shipped decisions against in-memory Windows registration, not the current user's shell.
. (Join-Path $PSScriptRoot 'Registration.ps1')
& {
    $runtime=Split-Path $Output; $installed=Split-Path $dll
    $identity=$manifest.Package.Identity
    $keys=@{}; $state=@{package=$null; packageSigner=$roles.package.subject; packagePin=$roles.package.thumbprints[-1]; status='Valid'; untrustedRoot=$true; wrongHash=$false; adds=0; removes=0; roots=$false}
    $key='HKCU:\Software\Classes\*\shell\Massdex.SyncShark'; $other='HKCU:\Software\Classes\Directory\shell\Unrelated'
    $contract=(Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'contract.json') | ConvertFrom-Json)
    $facts=[pscustomobject]@{contract=$contract;launcher=[SyncSharkIdentityPackage]::LauncherName;packageFile=(Split-Path -Leaf $Output);package=[pscustomobject]@{subject=$roles.package.subject;thumbprint=$roles.package.thumbprints[-1]}}
    $keys[$other]='foreign'; $expectedProjection="HKCU:\$($contract.ProjectionKey)"
    function Get-SyncSharkCurrentFamily($Name,$Publisher) { if ($Name -cne $manifest.Package.Identity.Name -or $Publisher -cne $roles.package.subject) { throw 'Wrong family query.' }; if ($state.package) { $state.package } }
    function Get-AuthenticodeSignature($LiteralPath) {
        if ($LiteralPath -ine $Output) { throw 'Unexpected signature target.' }
        @{Status=$state.status;SignerCertificate=@{Subject=$state.packageSigner;Thumbprint=$state.packagePin}}
    }
    function Test-ExplorerUntrustedRoot($Signature) { $Signature.Status -eq 'UnknownError' -and $state.untrustedRoot }
    function Add-AppxPackage($Path,$ExternalLocation,$ErrorAction,[switch]$ForceTargetApplicationShutdown) {
        if (!$ForceTargetApplicationShutdown) { throw 'Registration must request shutdown of target package processes.' }
        if ($Path -ine $Output -or $PSBoundParameters.ContainsKey('ExternalLocation')) { throw 'Wrong registration target.' }
        if ($state.package -and $state.package.EffectivePath -eq $runtime) { throw 'Sparse predecessor must be removed before registration.' }
        $state.adds++;$state.package=@{Id=@{Name=$identity.Name;Publisher=$identity.Publisher;FullName='fixture-package-full-name';Version=[version]"$Version.0"};InstalledLocation=@{Path=$installed};EffectivePath=$installed}
    }
    function Remove-AppxPackage($Package,$ErrorAction) { if ($Package -cne $state.package.Id.FullName) { throw 'Wrong removal target.' }; $state.removes++; $state.package=$null }
    function Get-AppxPackageManifest($Package,$ErrorAction) { $manifest }
    function Test-Path($LiteralPath,$PathType) { if ($LiteralPath -ceq $expectedProjection) { return $state.roots }; if ($LiteralPath.StartsWith('HKCU:')) { return $keys.ContainsKey($LiteralPath) }; Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath }
    function Get-ItemPropertyValue($LiteralPath,$Name,$ErrorAction) { if ($Name -cne 'SyncSharkOwner') { throw 'Unexpected owner read.' }; $keys[$LiteralPath] }
    function Get-Item($LiteralPath,$ErrorAction) { if ($LiteralPath -ne $expectedProjection) { throw 'Unexpected projection read.' }; if ($state.roots) { $k=[pscustomobject]@{};$k | Add-Member ScriptMethod GetValueNames { @('LocalRoots') };$k } }
    function Remove-ItemProperty($LiteralPath,$Name,$ErrorAction) { if ($LiteralPath -ne $expectedProjection -or $Name -cne 'LocalRoots') { throw 'Unexpected projection removal.' };$state.roots=$false }
    function Remove-Item($LiteralPath,[switch]$Recurse,$ErrorAction) { if ($keys[$LiteralPath] -cne 'Massdex.SyncShark') { throw 'Foreign removal.' };$keys.Remove($LiteralPath) }
    function Get-FileHash($LiteralPath,$InputStream,$Algorithm) { if ($InputStream) { Microsoft.PowerShell.Utility\Get-FileHash -InputStream $InputStream } elseif ($state.wrongHash) { @{Hash='tampered'} } else { Microsoft.PowerShell.Utility\Get-FileHash -LiteralPath $LiteralPath } }
    function Apply($op) {
        switch ($op) {
            Candidate { Read-ExplorerCandidate $runtime $Version $facts }
            Register { Register-ExplorerPackage $runtime $Version 'Sync Shark Desktop.exe' $facts }
            Verify { Assert-ExplorerPackage $runtime $Version 'Sync Shark Desktop.exe' $facts }
            Remove { Remove-ExplorerPackage $facts }
            VerifyAbsent { Assert-ExplorerAbsent $facts }
        }
    }
    function Reject($op,$key) {
        $text = [Massdex.SyncShark.SetupMessages]::Text($key,[object[]]@())
        try { Apply $op; throw 'Unexpected acceptance.' } catch { if ($_.Exception.Message -notlike "*$text*") { throw } }
    }
    $state.packageSigner=$roles.publisher.subject;Reject Register 'explorer.signer';if ($state.adds) { throw 'Registered before signer check.' };$state.packageSigner=$roles.package.subject
    $state.packagePin=$roles.package.thumbprints[0];Reject Candidate 'explorer.signer';if ($state.adds) {throw 'Wrong leaf changed registration.'};$state.packagePin=$roles.package.thumbprints[-1]
    # Our own certificate that Windows does not trust is no fault: the menu is left out. A changed file is one.
    $state.status='UnknownError';Apply Register;Apply Verify;if ($state.adds) { throw 'Registered a package Windows does not trust.' }
    $state.untrustedRoot=$false;Reject Register 'explorer.signer'
    $state.status='HashMismatch';Reject Register 'explorer.signer';$state.status='Valid'
    Apply Register;Apply Verify;Apply Register
    $state.package.EffectivePath=$installed+'\'; Apply Verify; Apply Register
    $state.package.EffectivePath=$installed; $state.package.InstalledLocation.Path=$installed+'\'; Apply Verify; Apply Register
    if ($state.adds -ne 1 -or $state.removes) { throw 'Repeat registration was not idempotent.' }
    $state.package.EffectivePath=$null; Reject Verify 'explorer.version'; Apply Register; Apply Verify
    if ($state.adds -ne 2 -or $state.removes) { throw 'An unknown root must re-register without removing the package.' }
    $state.package.EffectivePath=$runtime; Reject Verify 'explorer.version'; Apply Register
    $state.package.Id.Version=[version]'0.0.0.0';$keys[$key]='Massdex.SyncShark';Apply Register;Apply Verify
    if ($state.adds -ne 4 -or $state.removes -ne 1) { throw 'Only sparse conversion should remove the registered family before adding.' }
    if ($keys.ContainsKey($key)) { throw 'Owned legacy key was not removed.' }
    $state.wrongHash=$true;Reject Verify 'explorer.dll';$state.wrongHash=$false
    $keys[$key]='foreign';Reject Remove 'explorer.menu.collision';if (!$state.package -or $keys[$key] -cne 'foreign') { throw 'Collision changed registration.' };$keys[$key]='Massdex.SyncShark'
    $state.roots=$true;Apply Remove;Apply VerifyAbsent
    if ($keys.Count -ne 1 -or $keys[$other] -cne 'foreign' -or $state.roots) { throw 'Uninstall left owned data or removed a foreign key.' }
}
