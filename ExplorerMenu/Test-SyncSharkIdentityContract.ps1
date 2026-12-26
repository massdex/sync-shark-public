# Requires Windows with its in-box AppX packaging APIs and PowerShell 7.6+ (pwsh, Add-Type, .NET 10+).
#Requires -Version 7.6
param([Parameter(Mandatory)][string]$BuildRoot,[Parameter(Mandatory)][string]$Output,[Parameter(Mandatory)][string]$Version,
      [Parameter(Mandatory)][string]$Publisher,[Parameter(Mandatory)][string]$AppName,[Parameter(Mandatory)][string]$Dll)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'SyncShark.IdentityPackage.cs')
$source = Join-Path $PSScriptRoot 'contract.json'
$fixture = Join-Path $BuildRoot 'fixture-contract.json'
. (Join-Path $PSScriptRoot 'Invoke-SyncSharkIdentityPackage.ps1')
$template = Join-Path $PSScriptRoot ([SyncSharkIdentityPackage]::ManifestTemplateName)
function Manifest($facts) { [SyncSharkIdentityPackage]::Manifest('1.0.0.0','CN=Fixture','Fixture',$template,$facts,{ 'Description' },'x64') }
$contract = Read-SyncSharkIdentityContract $source
$expected = Manifest $contract
$json = [IO.File]::ReadAllText($source)
foreach ($invalid in $json.Replace(',', '{'), $json.Replace('{','{"AppId":"duplicate",'), $json.Replace('{','{"Extra":null,'), $json.Replace('{','{"Extra1":"value",')) {
    [IO.File]::WriteAllText($fixture,$invalid)
    try { $null = Manifest (Read-SyncSharkIdentityContract $fixture) } catch { if ($_.Exception.Message -cne [Massdex.SyncShark.SetupMessages]::Text('explorer.contract.flat',@())) { throw }; continue }
    throw 'Invalid Explorer contract accepted.'
}
[IO.File]::WriteAllText($fixture,$json.Replace('{','{"Extra":"ignored",'))
if ((Manifest (Read-SyncSharkIdentityContract $fixture)) -cne $expected) { throw 'Unknown string field changed the manifest.' }
foreach ($value in 'Fixture/App','Fixture\/App') {
    [IO.File]::WriteAllText($fixture,$json.Replace('"SyncShark"',('"' + $value + '"')))
    if ((Manifest (Read-SyncSharkIdentityContract $fixture)) -cne $expected.Replace('Id="SyncShark" Executable','Id="Fixture/App" Executable')) { throw 'Escaped contract value changed the manifest.' }
}
$logo = Join-Path (Split-Path $PSScriptRoot) 'apps/SyncShark.Desktop/Assets/SyncShark-64.png'
foreach ($wrong in @{ Version = '1.0'; Key = 'explorer.package.version' }, @{ Version = '1.0.0.0'; Output = $Output + '.zip'; Key = 'explorer.package.allocation' }) {
    $target = if ($wrong.Output) { $wrong.Output } else { $Output }
    try { [SyncSharkIdentityPackage]::Create($target,$logo,$Dll,$wrong.Version,$BuildRoot,$Publisher,$AppName,$template,$contract,$packageText,'x64') }
    catch { if ($_.Exception.GetBaseException().Message -cne $packageText.Invoke($wrong.Key,@())) { throw }; continue }
    throw "Accepted input for $($wrong.Key)."
}
[SyncSharkIdentityPackage]::Create($Output,$logo,$Dll,"$Version.0",$BuildRoot,$Publisher,$AppName,$template,$contract,$packageText,'x64')
