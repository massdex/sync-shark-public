# Unsigned offline packaging fixture; never registers a package or changes trust.
param([Parameter(Mandatory)][string]$BuildRoot,[Parameter(Mandatory)][string]$Output,[Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$BuildRoot=[IO.Path]::GetFullPath($BuildRoot); $Output=[IO.Path]::GetFullPath($Output)
Add-Type -Path (Join-Path $PSScriptRoot 'SyncShark.IdentityPackage.cs')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dll = Join-Path $BuildRoot 'desktop-build/native/SyncShark.Explorer.dll'
$logo = Join-Path (Split-Path $PSScriptRoot) 'apps/SyncShark.Desktop/Assets/SyncShark-64.png'
$roles = (Get-Content -Raw -LiteralPath (Join-Path (Split-Path $PSScriptRoot) 'tools/SyncShark.SignerIdentity.json') | ConvertFrom-Json).roles
$appName = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../core/SyncShark.Host/Presentation/desktop-strings.json') | ConvertFrom-Json).AppName
# The package adapter and the shipped registration read its errors from the setup catalogue, as setup and uninstall load it.
if (-not ('Massdex.SyncShark.SetupMessages' -as [type])) { Add-Type -Path (Join-Path (Split-Path $PSScriptRoot) 'Installer/SetupMessages.cs') -ReferencedAssemblies ([System.Xml.XmlDocument].Assembly.Location) }
[Massdex.SyncShark.SetupMessages]::Load((Join-Path (Split-Path $PSScriptRoot) 'Installer/setup-strings.xml'))
try { [SyncSharkIdentityPackage]::Create($Output,$logo,$dll,"$Version.0",$BuildRoot,$roles.package.subject,$appName,(Join-Path $PSScriptRoot 'contract.json')) } catch { $key = $_.Exception.GetBaseException().Message; if ($key -cmatch '^explorer\.[a-z.]+$') { throw ([Massdex.SyncShark.SetupMessages]::Text($key,[object[]]@())) }; throw }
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
$kits = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$mt = Get-ChildItem -Path (Join-Path $kits 'bin/*/x64/mt.exe') | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
foreach ($exe in 'Sync Shark Desktop.exe','Sync Shark.exe') {
    $path = Join-Path (Split-Path $Output) $exe
    $xml = Join-Path $BuildRoot "$exe.manifest"
    & $mt.FullName -nologo "-inputresource:$path;#1" "-out:$xml"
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
    $keys=@{}; $state=@{package=$null; packageSigner=$roles.package.subject; dllSigner=$roles.publisher.subject; wrongHash=$false; adds=0; removes=0; roots=$false}
    $key='HKCU:\Software\Classes\*\shell\Massdex.SyncShark'; $other='HKCU:\Software\Classes\Directory\shell\Unrelated'
    $contract=(Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'contract.json') | ConvertFrom-Json)
    $keys[$other]='foreign'; $expectedProjection="HKCU:\$($contract.ProjectionKey)"
    function Get-SyncSharkCurrentFamily($Name,$Publisher) { if ($Name -cne $manifest.Package.Identity.Name -or $Publisher -cne $roles.package.subject) { throw 'Wrong family query.' }; if ($state.package) { $state.package } }
    function Get-AuthenticodeSignature($LiteralPath) {
        $subject = if ($LiteralPath -ieq $Output) { $state.packageSigner } elseif ($LiteralPath -ieq $dll) { $state.dllSigner } else { throw 'Unexpected signature target.' }
        @{Status='Valid';SignerCertificate=@{Subject=$subject}}
    }
    function Add-AppxPackage($Path,$ExternalLocation,$ErrorAction) {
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
    function Apply($op) { Invoke-ExplorerPackage $op $runtime $Version 'Sync Shark Desktop.exe' $roles.package.subject $roles.publisher.subject $contract ([SyncSharkIdentityPackage]::LauncherName) }
    function Reject($op,$message) { try { Apply $op; throw 'Unexpected acceptance.' } catch { if ($_.Exception.Message -notlike $message) { throw } } }
    $state.packageSigner=$roles.publisher.subject;Reject Register '*signer mismatch*';if ($state.adds) { throw 'Registered before signer check.' };$state.packageSigner=$roles.package.subject
    Apply Register;Apply Verify;Apply Register
    $state.package.EffectivePath=$installed+'\'; Apply Verify; Apply Register
    $state.package.EffectivePath=$installed; $state.package.InstalledLocation.Path=$installed+'\'; Apply Verify; Apply Register
    if ($state.adds -ne 1 -or $state.removes) { throw 'Repeat registration was not idempotent.' }
    $state.package.EffectivePath=$null; Reject Verify '*package root mismatch*'; Apply Register; Apply Verify
    if ($state.adds -ne 2 -or $state.removes) { throw 'An unknown root must re-register without removing the package.' }
    $state.package.EffectivePath=$runtime; Reject Verify '*package root mismatch*'; Apply Register
    $state.package.Id.Version=[version]'0.0.0.0';$keys[$key]='Massdex.SyncShark';Apply Register;Apply Verify
    if ($state.adds -ne 4 -or $state.removes -ne 1) { throw 'Only sparse conversion should remove the registered family before adding.' }
    if ($keys.ContainsKey($key)) { throw 'Owned legacy key was not removed.' }
    $state.dllSigner=$roles.package.subject;Reject Verify '*differs from the signed package*';$state.dllSigner=$roles.publisher.subject
    $state.wrongHash=$true;Reject Verify '*differs from the signed package*';$state.wrongHash=$false
    $keys[$key]='foreign';Reject Remove '*ownership collision*';if (!$state.package -or $keys[$key] -cne 'foreign') { throw 'Collision changed registration.' };$keys[$key]='Massdex.SyncShark'
    $state.roots=$true;Apply Remove;Apply VerifyAbsent
    if ($keys.Count -ne 1 -or $keys[$other] -cne 'foreign' -or $state.roots) { throw 'Uninstall left owned data or removed a foreign key.' }
}
