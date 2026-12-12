# Windows; shell/interpreter: PowerShell 7+ (pwsh). Offline: no adb or Dropbox client required.
#requires -Version 7.0
$ErrorActionPreference='Stop'; . "$PSScriptRoot/Plan.ps1"; . "$PSScriptRoot/Run.ps1"
$State='Foreground','ForceStopped'; $Size=1024,2048; $steps=@(Get-Steps); $matrix=@(Get-Matrix)
if ($matrix.Count -ne 8 -or @(& "$PSScriptRoot/Invoke-AndroidLive.ps1" -WhatIf -State $State -Size $Size).Count -ne $matrix.Count*$steps.Count) {throw 'matrix mismatch'}
# In-memory endpoints and command log: no adb, local files, or remote writes.
$fake=@{Phone=@{};Dropbox=@{}}; $log=[Collections.Generic.List[string]]::new()
function Invoke-Fake($side,$step,$hash) {
    if ($failStep -and $step.Case -ceq $failStep) { throw 'simulated file step failure' }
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
    $fakeDevice.Setting=$old; try { Invoke-AwakeArm $null (Read-StayAwakeSetting) } catch { if ($_.Exception.Message -ne 'simulated arm failure') { throw } }
    if ($fakeDevice.Setting -cne $old) { throw 'original setting lost' }
}
'PASS: both removal routes, sleep/doze detection, and stay-awake restoration on failure.'

# File steps, setup and real local snapshots through the fixture's own helpers.
$fixtureRoot=[IO.Directory]::CreateTempSubdirectory('android-live-fixture-').FullName
try {
    $dr=Join-Path $fixtureRoot 'dropbox'; $null=New-Item -ItemType Directory -Path $dr
    $payload=Join-Path $fixtureRoot 'payload.bin'; $hash=New-Payload $payload 1024 0
    $payloadEdit=Join-Path $fixtureRoot 'payload-edit.bin'; $hashEdit=New-Payload $payloadEdit 1024 1
    if ($hash -ceq $hashEdit -or $hash -cne (New-Payload (Join-Path $fixtureRoot 'same.bin') 1024 0)) { throw 'payload digest not deterministic' }
    $expected=[hashtable]::new([StringComparer]::Ordinal)
    foreach ($step in @(
        [pscustomobject]@{Op='mkdir';Path='box';To=$null},
        [pscustomobject]@{Op='mkdir';Path='target';To=$null},
        [pscustomobject]@{Op='add';Path='box/item.bin';To=$null},
        [pscustomobject]@{Op='edit';Path='box/item.bin';To=$null},
        [pscustomobject]@{Op='rename';Path='box/item.bin';To='box/name.bin'},
        [pscustomobject]@{Op='move';Path='box/name.bin';To='target/name.bin'},
        [pscustomobject]@{Op='delete';Path='target/name.bin';To=$null},
        [pscustomobject]@{Op='rmdir';Path='target';To=$null},
        [pscustomobject]@{Op='rmdir';Path='box';To=$null})) {
        $stepHash=switch ($step.Op) { add {$hash} edit {$hashEdit} default {$null} }
        $file=if ($step.Op -eq 'edit') {$payloadEdit} else {$payload}
        $expected=Get-NextTree $expected $step $stepHash
        Invoke-Step Dropbox $step $file
        if (!(Test-SameTree $expected (Get-Snapshot Dropbox))) { throw "snapshot mismatch after $($step.Op) $($step.Path)" }
    }
    'PASS: file steps and local snapshots match the planned tree.'

    # The phone root must end absolutely; a trailing newline is not part of an authorised path.
    $DropboxRoot=Join-Path $fixtureRoot 'sync-shark-live'; $PhoneRoot='/storage/emulated/0/test/sync-shark-live'
    $goodPhoneRoot=$PhoneRoot; $PhoneRoot=$goodPhoneRoot+"`n"
    try { Initialize-Roots; throw 'trailing newline accepted' } catch { if ($_.Exception.Message -ne 'invalid dedicated roots') { throw } }
    $PhoneRoot=$goodPhoneRoot
    'PASS: a trailing newline in the phone root is refused.'

    # Setup creates and verifies both markers through the existing phone/desktop boundary.
    $PhoneRoot=$goodPhoneRoot
    $phoneDirs=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $phoneFiles=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $phoneMkdir=$true
    function Sh($cmd) {
        if ($cmd -cmatch "^if test -e '([^']+)'; then echo exists; fi\z") { if ($phoneDirs.Contains($Matches[1]) -or $phoneFiles.ContainsKey($Matches[1])) {return 'exists'}; return }
        if ($cmd -cmatch "^mkdir '(.+)'\z") { if ($phoneMkdir) { $null=$phoneDirs.Add($Matches[1]) }; return }
        if ($cmd -cmatch "^set -C; printf '%s' '([^']+)' > '([^']+)'\z") {
            $token=$Matches[1]; $path=$Matches[2]; $parent=$path.Substring(0,$path.LastIndexOf('/'))
            if (!$phoneDirs.Contains($parent)) { throw 'adb command failed' }
            $phoneFiles[$path]=$token; return
        }
        if ($cmd -cmatch "^cat '([^']+)'\z") { return $phoneFiles[$Matches[1]] }
        if ($cmd -cmatch '^test ! -L ') { return }
        throw "unexpected setup command: $cmd"
    }
    $Setup=$true; Initialize-Roots; $Setup=$false
    $localToken=[IO.File]::ReadAllText((Join-Path $DropboxRoot 'sync-shark-live.marker'))
    if ($phoneFiles.Count -ne 1 -or $localToken -cne @($phoneFiles.Values)[0]) { throw 'setup marker mismatch' }
    Initialize-Roots
    'PASS: setup creates and verifies matching markers.'

    # Setup must fail when the phone directory was not created.
    $DropboxRoot=Join-Path $fixtureRoot 'missing/sync-shark-live'
    $phoneDirs.Clear(); $phoneFiles.Clear(); $phoneMkdir=$false
    try { $Setup=$true; Initialize-Roots; throw 'setup accepted a missing phone directory' }
    catch { if ($_.Exception.Message -ne 'adb command failed') { throw } }
    $Setup=$false; $phoneMkdir=$true
    'PASS: setup fails when the phone directory was not created.'
} finally { Remove-Item -LiteralPath $fixtureRoot -Recurse -Force }

# Report rows, prerequisite branches and cleanup failure through the production Invoke-Arm path.
. "$PSScriptRoot/Run.ps1"
$armRoot=[IO.Directory]::CreateTempSubdirectory('android-live-arm-').FullName
try {
    $PhoneRoot='/storage/emulated/0/test/sync-shark-live'; $DropboxRoot=Join-Path $armRoot 'dropbox'
    $null=New-Item -ItemType Directory -Path $DropboxRoot
    $TimeoutSec=5; $PollMs=1; $pkg='io.massdex.syncshark'; $OutputFolder=$armRoot
    $payloads=@{}
    foreach ($op in 'add','edit') { $payloads["${op}-1024"]=@("hash-$op","hash-$op") }
    $failStep=$null; $restoreFailure=$false; $readFailure=$false
    function Sh($cmd) {
        if ($cmd -cmatch "^mkdir '(.+)'\z") { $null=New-Item -ItemType Directory -Path (Join-Path $DropboxRoot $Matches[1].Split('/')[-1]) -Force; return }
        if ($cmd -ceq 'settings get global stay_on_while_plugged_in') { if ($readFailure) { throw 'adb command failed' }; return 'null' }
        if ($cmd -ceq 'svc power stayon true') { return }
        if ($cmd -ceq 'settings delete global stay_on_while_plugged_in') { if ($restoreFailure) { throw 'adb command failed' }; return }
        return
    }
    function Initialize-Roots {}
    function Open-App {}
    function Set-AppState($s) {}
    function Assert-AppState($s) {}
    function Get-Snapshot($side) { $fake[$side] }
    function Invoke-Step($side,$step,$payload) { Invoke-Fake $side $step $payload; $fake['Dropbox']=$fake[$side].Clone() }
    $arm=[pscustomobject]@{State='Foreground';Size=1024;Side='Phone'}
    $fake=@{Phone=@{};Dropbox=@{}}; $rows=[Collections.Generic.List[object]]::new()
    Invoke-Arm $arm
    if ($rows.Count -ne 11 -or @($rows | Where-Object Status -cne 'PASS').Count) { throw 'PASS rows not produced' }
    'PASS: report rows show PASS through the production arm path.'

    $fake=@{Phone=@{};Dropbox=@{}}; $rows=[Collections.Generic.List[object]]::new(); $failStep='A05'
    Invoke-Arm $arm
    $failed=@($rows | Where-Object Status -ceq 'FAIL')
    $dependents=@($rows[4..10] | Where-Object Status -cne 'FAIL')
    $detailOk=$rows[4].Detail -match 'prerequisite A05 edit box/item\.bin failed'
    if ($failed.Count -ne 8 -or $rows[3].Status -cne 'FAIL' -or !$detailOk -or $dependents.Count) { throw 'prerequisite rows not reported' }
    $failStep=$null
    'PASS: a failed step marks its dependents FAIL with the prerequisite named.'

    # A restore failure reaches the real report files and names the skipped Foreground cells.
    $fake=@{Phone=@{};Dropbox=@{}}; $rows=[Collections.Generic.List[object]]::new(); $restoreFailure=$true
    $matrix=@([pscustomobject]@{State='Foreground';Size=1024;Side='Phone'},[pscustomobject]@{State='Foreground';Size=2048;Side='Phone'},[pscustomobject]@{State='Background';Size=1024;Side='Phone'})
    try { Invoke-Matrix $matrix; throw 'missing cleanup failure' } catch { if ($_.Exception.Message -ne 'adb command failed') { throw } }
    $report=@(Get-Content -LiteralPath (Join-Path $OutputFolder 'results.json') -Raw | ConvertFrom-Json)
    $markdown=Get-Content -LiteralPath (Join-Path $OutputFolder 'results.md') -Raw
    $restoreFail=@($report | Where-Object { $_.Status -ceq 'FAIL' -and $_.Detail -ceq 'foreground cleanup failed: adb command failed' })
    $skipped=@($report | Where-Object { $_.Status -ceq 'SKIP' -and $_.State -ceq 'Foreground' -and $_.Bytes -eq 2048 })
    $background=@($report | Where-Object { $_.State -ceq 'Background' -and $_.Status -ceq 'PASS' })
    if ($restoreFail.Count -ne 1 -or $skipped.Count -ne 1 -or $skipped[0].Detail -cne 'foreground arm skipped after earlier failure: adb command failed' -or $background.Count -ne 11 -or $markdown -notmatch '\| SKIP \|' -or $markdown -notmatch 'foreground cleanup failed: adb command failed') { throw 'cleanup failure missing from reports' }
    $restoreFailure=$false
    'PASS: a restore failure is written into both reports with the skipped Foreground cells.'

    # A failed initial settings read is a preflight failure, never a cleanup that ran.
    $fake=@{Phone=@{};Dropbox=@{}}; $rows=[Collections.Generic.List[object]]::new(); $readFailure=$true
    $matrix=@([pscustomobject]@{State='Foreground';Size=1024;Side='Phone'},[pscustomobject]@{State='Foreground';Size=2048;Side='Phone'},[pscustomobject]@{State='Background';Size=1024;Side='Phone'})
    try { Invoke-Matrix $matrix; throw 'missing preflight failure' } catch { if ($_.Exception.Message -ne 'adb command failed') { throw } }
    $report=@(Get-Content -LiteralPath (Join-Path $OutputFolder 'results.json') -Raw | ConvertFrom-Json)
    $markdown=Get-Content -LiteralPath (Join-Path $OutputFolder 'results.md') -Raw
    $preflightFail=@($report | Where-Object { $_.Status -ceq 'FAIL' -and $_.Detail -ceq 'foreground preflight read failed: adb command failed' })
    $skipped=@($report | Where-Object { $_.Status -ceq 'SKIP' -and $_.State -ceq 'Foreground' -and $_.Bytes -eq 2048 })
    $background=@($report | Where-Object { $_.State -ceq 'Background' -and $_.Status -ceq 'PASS' })
    if ($preflightFail.Count -ne 1 -or $skipped.Count -ne 1 -or $skipped[0].Detail -cne 'foreground arm skipped after earlier failure: adb command failed' -or $background.Count -ne 11 -or $markdown -notmatch '\| FAIL \|' -or $markdown -notmatch 'foreground preflight read failed: adb command failed' -or $markdown -match 'cleanup failed') { throw 'preflight failure missing from reports' }
    $readFailure=$false
    'PASS: a failed preflight read names its phase and never reports cleanup.'
} finally { Remove-Item -LiteralPath $armRoot -Recurse -Force }

# Foreground requires both the app on top and active stay-on, with distinct reasons.
. "$PSScriptRoot/Device.ps1"
$foreground=@{Top=$pkg;StayOn=$true}
function Sh($cmd) {
    switch -Wildcard ($cmd) {
        'dumpsys activity activities' { return "  topResumedActivity=ActivityRecord{abcd u0 $($foreground.Top)/.Launcher t552}" }
        'dumpsys power' { if ($foreground.StayOn) { return "mWakefulness=Awake`nmStayOn=true" } else { return 'mWakefulness=Awake' } }
        default { throw "unexpected foreground command: $cmd" }
    }
}
Assert-AppState Foreground
$foreground.StayOn=$false
try { Assert-AppState Foreground; throw 'missing stay-awake refusal' } catch { if ($_.Exception.Message -ne 'phone not staying awake') { throw } }
$foreground.StayOn=$true; $foreground.Top='other.app'
try { Assert-AppState Foreground; throw 'missing foreground refusal' } catch { if ($_.Exception.Message -ne 'app not foreground') { throw } }
'PASS: foreground and stay-awake checks report separately.'

# The verified launcher component passes literally to the device shell.
$launcherCapture=@{Command=$null}
function Sh($cmd) {
    if ($cmd -like 'cmd package resolve-activity *') {
        return 'priority=0 preferredOrder=0 match=0x108000 specificIndex=-1 isDefault=true','io.massdex.syncshark/.$Launcher'
    }
    if ($cmd -like 'am start -W -n *') { $launcherCapture.Command=$cmd; return }
    throw "unexpected launcher command: $cmd"
}
Open-App
if ($launcherCapture.Command -cne "am start -W -n 'io.massdex.syncshark/.`$Launcher'") { throw 'launcher component not quoted' }
'PASS: the launcher component passes literally to the device shell.'
