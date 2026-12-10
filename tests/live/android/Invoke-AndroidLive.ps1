# Windows; shell/interpreter: PowerShell 7+ (pwsh). Live tools: adb, authorized Android device, Dropbox desktop client.
#requires -Version 7.0
[CmdletBinding()]
param([switch]$WhatIf,[switch]$Setup,[string]$Adb,[string]$Serial,[string]$PhoneRoot,[string]$DropboxRoot,[string]$OutputFolder,
    [ValidateSet('Foreground','Background','SwipedAway','ScreenOff','AfterReboot','ForceStopped')][string[]]$State=@('Foreground','Background','SwipedAway','ScreenOff','AfterReboot','ForceStopped'),
    # Owner's live matrix: one small, medium and large payload. Timing budgets have no defaults.
    [ValidateRange('Positive')][int[]]$Size=@(1KB,5MB,100MB),[ValidateRange('Positive')][int]$TimeoutSec,[ValidateRange('Positive')][int]$PollMs)
$ErrorActionPreference='Stop'; . "$PSScriptRoot/Plan.ps1"
if ($WhatIf) { if ($Setup) {'Setup: create two new dedicated roots and matching markers'} else {
    foreach ($arm in Get-Matrix) { foreach ($step in Get-Steps) { "$($arm.State) $($arm.Side) $($arm.Size) $($step.Case) $($step.Op) $($step.Path) $($step.To)" } }
}; return }
if (!$TimeoutSec -or (!$Setup -and !$PollMs)) { throw 'supply TimeoutSec for adb and PollMs for live checks' }
if ([TimeSpan]::FromSeconds($TimeoutSec).TotalMilliseconds -gt [int]::MaxValue) { throw 'timeout exceeds process wait range' }
if (!$Adb -or !$Serial -or !$PhoneRoot -or !$DropboxRoot -or (!$Setup -and !$OutputFolder)) {throw 'explicit adb, serial, both roots and run output required'}
. "$PSScriptRoot/Device.ps1"; . "$PSScriptRoot/Fixture.ps1"; . "$PSScriptRoot/Run.ps1"
$pkg='io.massdex.syncshark'; $Adb=(Get-Command $Adb -CommandType Application).Source
if ((Sh 'am get-current-user') -ne '0') {throw 'requires primary Android user'}
Initialize-Roots; if ($Setup) {return}
$DropboxRoot=[IO.Path]::GetFullPath($DropboxRoot); $OutputFolder=[IO.Path]::GetFullPath($OutputFolder)
if ($OutputFolder -eq $DropboxRoot -or $OutputFolder.StartsWith($DropboxRoot+[IO.Path]::DirectorySeparatorChar,'OrdinalIgnoreCase') -or [IO.Path]::Exists($OutputFolder)) { throw 'use a new output folder outside the synced root' }
Assert-LocalChain $OutputFolder; $null=New-Item -ItemType Directory -Path $OutputFolder
$rows=[Collections.Generic.List[object]]::new(); $payloads=@{}
foreach ($n in $Size | Select-Object -Unique) { foreach ($op in 'add','edit') {
    $file=Join-Path $OutputFolder "$op-$n.bin"; $payloads["$op-$n"]=@($file,(New-Payload $file $n ([int]($op -eq 'edit'))))
} }
foreach ($arm in Get-Matrix) { if ($arm.State -eq 'Foreground') { Invoke-AwakeArm $arm } else { Invoke-Arm $arm }; Write-Reports }
if ($rows.Status -contains 'FAIL') { throw 'one or more endpoint checks failed; see report' }
