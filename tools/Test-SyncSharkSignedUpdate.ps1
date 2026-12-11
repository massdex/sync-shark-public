# Offline, read-only role checks on two real signed setups and the publisher-signed CLI. Never launches a candidate.
#Requires -Version 7.6
param([Parameter(Mandatory)][string]$DesktopAssembly,[Parameter(Mandatory)][string]$Version,[Parameter(Mandatory)][string]$X64Setup,[Parameter(Mandatory)][string]$Arm64Setup,[Parameter(Mandatory)][string]$SignedCli)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSScriptRoot 'SyncShark.Release.psm1')
$assembly=[Reflection.Assembly]::LoadFrom($DesktopAssembly)
$setupName=$assembly.GetType('Massdex.SyncShark.Desktop.Services.ReleaseUpdates',$true).GetMethod('SetupName',[Reflection.BindingFlags]'Static,NonPublic')
$verifier=$assembly.GetType('SyncShark.Cli.Shared.PeerIdentity',$true).GetMethod('SignedProduct',[Reflection.BindingFlags]'Static,NonPublic',$null,[type[]]@([string],[string]),$null)
foreach ($arch in 'x64','arm64') {
    $path=if ($arch -eq 'x64') {$X64Setup} else {$Arm64Setup};$other=if ($arch -eq 'x64') {'arm64'} else {'x64'}
    $otherVersion=[version]$Version; $otherVersion=[version]::new($otherVersion.Major,$otherVersion.Minor,($otherVersion.Build+1));
    $name=Get-SyncSharkSetupName $Version $arch
    if ($setupName.Invoke($null,@([version]$Version,[Runtime.InteropServices.Architecture]$arch)) -cne $name) { throw 'Desktop and release setup names differ.' }
    $held=[IO.File]::OpenRead($path)
    try {
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo($path).OriginalFilename -cne $name -or !$verifier.Invoke($null,@($path,$name))) {throw 'Signed setup was refused.'}
        foreach ($wrong in (Get-SyncSharkSetupName $Version $other),(Get-SyncSharkSetupName $otherVersion $arch)) {
            if ($verifier.Invoke($null,@($path,$wrong))) {throw 'Signed setup for the wrong offer was accepted.'}
        }
        $dir=[IO.Directory]::CreateTempSubdirectory('setup-role-'); $renamed=Join-Path $dir.FullName $name
        try { [IO.File]::Copy($SignedCli,$renamed);if ($verifier.Invoke($null,@($renamed,$name))) {throw 'Renamed signed CLI was accepted.'} }
        finally { [IO.File]::Delete($renamed);$dir.Delete() }
    } finally {$held.Dispose()}
}
