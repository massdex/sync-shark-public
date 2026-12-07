# Unsigned offline packaging fixture; never registers a package or changes trust.
param([Parameter(Mandatory)][string]$BuildRoot,[Parameter(Mandatory)][string]$Output,[Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'SyncShark.IdentityPackage.cs')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dll = Join-Path $BuildRoot 'desktop-build/native/SyncShark.Explorer.dll'
$logo = Join-Path (Split-Path $PSScriptRoot) 'apps/SyncShark.Desktop/Assets/SyncShark-64.png'
[SyncSharkIdentityPackage]::Create($Output,$logo,$dll,"$Version.0",$BuildRoot)
$zip=[IO.Compression.ZipFile]::OpenRead($Output)
try {
    $stream=$zip.GetEntry('SyncShark.Explorer.dll').Open()
    try { if ((Get-FileHash -InputStream $stream).Hash -cne (Get-FileHash -LiteralPath $dll).Hash) { throw 'Embedded DLL differs.' } } finally { $stream.Dispose() }
    $reader=[IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
    try { [xml]$manifest=$reader.ReadToEnd() } finally { $reader.Dispose() }
    $releasePublisher = (Get-Content -Raw -LiteralPath (Join-Path (Split-Path $PSScriptRoot) 'tools/SyncShark.SignerIdentity.json') | ConvertFrom-Json).roles.publisher.subject
    if ($manifest.Package.Identity.Name -cne 'Massdex.SyncShark' -or $manifest.Package.Identity.Publisher -cne $releasePublisher) { throw 'Manifest does not identify the release publisher and application.' }
    $app=$manifest.Package.Applications.Application
    if ($manifest.Package.Identity.Version -ne "$Version.0" -or $app.Executable -cne 'Sync Shark Desktop.exe' -or $app.Id -cne 'SyncShark' -or ($app.SelectNodes('.//*[local-name()="ItemType"]').Type -join ',') -cne '*,Directory' -or $app.SelectSingleNode('.//*[local-name()="Class"]').Path -cne 'SyncShark.Explorer.dll') { throw 'Fixture package identity or declarations differ.' }
} finally { $zip.Dispose() }

# Exercise the shipped decisions against in-memory Windows registration, not the current user's shell.
. (Join-Path $PSScriptRoot 'Registration.ps1')
& {
    $runtime=Split-Path $Output; $installed=Split-Path $dll
    $identity=$manifest.Package.Identity
    $keys=@{}; $state=@{package=$null; signer=$releasePublisher; wrongHash=$false; adds=0; roots=$false}
    $key='HKCU:\Software\Classes\*\shell\Massdex.SyncShark'; $other='HKCU:\Software\Classes\Directory\shell\Unrelated'
    $keys[$other]='foreign'; $projection='HKCU:\Software\Massdex\SyncShark\ExplorerMenu'
    function Get-SyncSharkCurrentFamily($Name,$Publisher) { if ($Name -cne $manifest.Package.Identity.Name -or $Publisher -cne $releasePublisher) { throw 'Wrong family query.' }; if ($state.package) { $state.package } }
    function Get-AuthenticodeSignature($LiteralPath) { @{Status='Valid';SignerCertificate=@{Subject=$state.signer}} }
    function Add-AppxPackage($Path,$ExternalLocation,$ErrorAction) {
        if ($Path -ine $Output -or $ExternalLocation -ine $runtime) { throw 'Wrong registration target.' }
        $state.adds++;$state.package=@{Id=@{Name=$identity.Name;Publisher=$identity.Publisher;FullName='fixture-package-full-name';Version=[version]"$Version.0"};InstalledLocation=@{Path=$installed};EffectiveExternalPath=$runtime}
    }
    function Remove-AppxPackage($Package,$ErrorAction) { if ($Package -cne $state.package.Id.FullName) { throw 'Wrong removal target.' }; $state.package=$null }
    function Get-AppxPackageManifest($Package,$ErrorAction) { $manifest }
    function Test-Path($LiteralPath,$PathType) { if ($LiteralPath -ceq $projection) { return $state.roots }; if ($LiteralPath.StartsWith('HKCU:')) { return $keys.ContainsKey($LiteralPath) }; Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath }
    function Get-ItemPropertyValue($LiteralPath,$Name,$ErrorAction) { if ($Name -cne 'SyncSharkOwner') { throw 'Unexpected owner read.' }; $keys[$LiteralPath] }
    function Get-Item($LiteralPath,$ErrorAction) { if ($LiteralPath -ne $projection) { throw 'Unexpected projection read.' }; if ($state.roots) { $k=[pscustomobject]@{};$k | Add-Member ScriptMethod GetValueNames { @('LocalRoots') };$k } }
    function Remove-ItemProperty($LiteralPath,$Name,$ErrorAction) { if ($LiteralPath -ne $projection -or $Name -cne 'LocalRoots') { throw 'Unexpected projection removal.' };$state.roots=$false }
    function Remove-Item($LiteralPath,[switch]$Recurse,$ErrorAction) { if ($keys[$LiteralPath] -cne 'Massdex.SyncShark') { throw 'Foreign removal.' };$keys.Remove($LiteralPath) }
    function Get-FileHash($LiteralPath,$InputStream,$Algorithm) { if ($InputStream) { Microsoft.PowerShell.Utility\Get-FileHash -InputStream $InputStream } elseif ($state.wrongHash) { @{Hash='tampered'} } else { Microsoft.PowerShell.Utility\Get-FileHash -LiteralPath $LiteralPath } }
    function Apply($op) { Invoke-ExplorerPackage $op $runtime $Version 'Sync Shark Desktop.exe' }
    function Reject($op,$message) { try { Apply $op; throw 'Unexpected acceptance.' } catch { if ($_.Exception.Message -notlike $message) { throw } } }
    $state.signer='Unexpected';Reject Register '*signer mismatch*';if ($state.adds) { throw 'Registered before signer check.' };$state.signer=$releasePublisher
    Apply Register;Apply Verify;Apply Register
    $state.package.Id.Version=[version]'0.0.0.0';$keys[$key]='Massdex.SyncShark';Apply Register;Apply Verify
    if ($keys.ContainsKey($key)) { throw 'Owned legacy key was not removed.' }
    $state.wrongHash=$true;Reject Verify '*differs from the signed package*';$state.wrongHash=$false
    $keys[$key]='foreign';Reject Remove '*ownership collision*';if (!$state.package -or $keys[$key] -cne 'foreign') { throw 'Collision changed registration.' };$keys[$key]='Massdex.SyncShark'
    $state.roots=$true;Apply Remove;Apply VerifyAbsent
    if ($keys.Count -ne 1 -or $keys[$other] -cne 'foreign' -or $state.roots) { throw 'Uninstall left owned data or removed a foreign key.' }
}
