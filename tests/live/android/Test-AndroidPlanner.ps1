# Windows; shell/interpreter: PowerShell 7+ (pwsh). Offline: no adb or Dropbox client required.
#requires -Version 7.0
$ErrorActionPreference='Stop'; . "$PSScriptRoot/Plan.ps1"; . "$PSScriptRoot/Run.ps1"
$State='Foreground','ForceStopped'; $Size=1024,2048; $steps=@(Get-Steps); $matrix=@(Get-Matrix)
if ($matrix.Count -ne 8 -or @(& "$PSScriptRoot/Invoke-AndroidLive.ps1" -WhatIf -State $State -Size $Size).Count -ne $matrix.Count*$steps.Count) {throw 'matrix mismatch'}
# In-memory endpoints and command log: no adb, local files, or remote writes.
$fake=@{Phone=@{};Dropbox=@{}}; $log=[Collections.Generic.List[string]]::new()
function Invoke-Fake($side,$step,$hash) {
    $disk=$fake[$side]; $k=$step.Path; $log.Add("$side $($step.Op) $k")
    switch ($step.Op) {
        mkdir {$disk.Add($k,'dir')}; add {$disk.Add($k,$hash)}; edit {if (!$disk.ContainsKey($k)){throw 'missing file'}; $disk[$k]=$hash}
        {$_ -in 'rename','move'} { foreach ($key in @($disk.Keys)) { if ($key -eq $k -or $key -like "$k/*") {
            $disk.Add($step.To+$key.Substring($k.Length),$disk[$key]); $disk.Remove($key)
        } } }; default { if (!$disk.ContainsKey($k)){throw 'missing delete target'}; $disk.Remove($k) }
    }
}
function Get-Snapshot($side) { $fake[$side] }
foreach ($arm in $matrix) {
    $src=$arm.Side; $dst=if ($src -eq 'Phone') {'Dropbox'} else {'Phone'}; $expected=@{}
    foreach ($step in $steps) {
        $before=$expected; $hash="bytes-$($arm.Size)-$($step.Op)"; Invoke-Fake $src $step $hash
        $expected=Get-NextTree $before $step $hash
        if (!(Test-SameTree $before $fake[$dst])) {throw 'peer changed before sync'}
        if ($arm.State -eq 'ForceStopped') { $TimeoutSec=0; Wait-Trees $src $expected $before -Hold }
        $fake[$dst]=$fake[$src].Clone(); Wait-Trees $src $expected $expected
    }
    if ($expected.Count -or $fake[$src].Count) {throw 'fixture not empty'}
}
$TimeoutSec=0; $fake.Phone=@{extra='unexpected'}; try {Wait-Trees Phone @{} @{}; throw 'missing negative check'} catch {if ($_.Exception.Message -ne 'endpoint convergence timed out') {throw}}
"PASS: $($matrix.Count) arms, $($log.Count) fake operations, dry run and divergence detection. No live observations."
. "$PSScriptRoot/Device.ps1"
function Sh($cmd) {
    if ($cmd -eq 'dumpsys activity recents') { return '  * Recent #0: Task{abc #552 type=standard A=12345:io.massdex.syncshark}' }
    '  topResumedActivity=ActivityRecord{abcd u0 io.massdex.syncshark/.Launcher t552}'
}
$pkg='io.massdex.syncshark'; if ((Get-AppTasks) -ne '552' -or (Get-Top) -ne $pkg) {throw 'state parser mismatch'}
'PASS: recent task and top activity parsing (synthetic fixtures).'
. "$PSScriptRoot/Fixture.ps1"
$DropboxRoot='C:\unsafe\..\sync-shark-live'; $PhoneRoot='/storage/emulated/0/sync-shark-live'; try {
    Initialize-Roots; throw 'missing traversal check'
} catch { if ($_.Exception.Message -ne 'invalid dedicated roots') {throw} }
'PASS: traversal refused before any filesystem or adb operation.'

# Sample Android state output and refusals without changing a real device.
$PollMs=1 # Synthetic fixture: smallest positive poll interval.
$swipe=@{}; $fakeDevice=@{}
function Open-App { $fakeDevice.Task='552' }
function Get-AppTasks { if ($fakeDevice.Task) { $fakeDevice.Task } }
function Sh($cmd) {
    switch -Wildcard ($cmd) {
        'if am stack remove 552 *' {
            if ($fakeDevice.Refuse) { return 'refused' }; $fakeDevice.Task=$null; return 'removed'
        }
        'input keyevent KEYCODE_APP_SWITCH' { return }
        'uiautomator dump /dev/tty' { return '<?xml version="1.0"?><hierarchy><node resource-id="launcher:id/task_view" content-desc="Sync Shark" bounds="[0,0][20,40]"/></hierarchy>' }
        'input swipe 10 20 10 0' { $fakeDevice.Task=$null; return }
        'dumpsys power' { return "mWakefulness=$($fakeDevice.Power)" }
        'settings get global *' { return $fakeDevice.Setting }
        'svc power stayon true' { $fakeDevice.Setting='changed'; return }
        'settings delete global *' { $fakeDevice.Setting='null'; return }
        'settings put global *' { $fakeDevice.Setting=$cmd.Split(' ')[-1]; return }
        default { throw 'unexpected fake device command' }
    }
}
foreach ($refusal in $false,$true) {
    $fakeDevice.Refuse=$refusal; Set-AppState SwipedAway
    if ($swipe.Method -ne $(if ($refusal) {'Recents swipe'} else {'am stack remove'})) { throw 'incorrect removal route' }
}
foreach ($stateName in 'Dozing','Asleep','Awake') {
    $fakeDevice.Power=$stateName; try { Assert-AppState ScreenOff; if ($stateName -eq 'Awake') { throw 'awake accepted' } }
    catch { if ($stateName -ne 'Awake' -or $_.Exception.Message -ne 'sleep not observed') { throw } }
}
function Invoke-Arm($arm) { if ($fakeDevice.Setting -ne 'changed') { throw 'not held awake' }; throw 'simulated arm failure' }
foreach ($old in 'null','2') {
    $fakeDevice.Setting=$old; try { Invoke-AwakeArm $null } catch { if ($_.Exception.Message -ne 'simulated arm failure') { throw } }
    if ($fakeDevice.Setting -cne $old) { throw 'original setting lost' }
}
'PASS: both removal routes, sleep/doze detection, and stay-awake restoration on failure.'
