# Windows; shell/interpreter: PowerShell 7+ (pwsh). Live tools: adb, authorized Android device, Dropbox desktop client.
function Invoke-Device([string[]]$Argv) {
    $pi=[Diagnostics.ProcessStartInfo]::new($Adb); $pi.UseShellExecute=$false
    $pi.RedirectStandardOutput=$pi.RedirectStandardError=$true
    foreach ($a in @('-s',$Serial)+$Argv) { $pi.ArgumentList.Add($a) }
    $p=[Diagnostics.Process]::Start($pi)
    try {
        $stdout=$p.StandardOutput.ReadToEndAsync(); $stderr=$p.StandardError.ReadToEndAsync()
        if (!$p.WaitForExit([int][TimeSpan]::FromSeconds($TimeoutSec).TotalMilliseconds)) { $p.Kill($true); throw 'adb command timed out' }
        if ($p.ExitCode) { throw 'adb command failed' }; $stdout.GetAwaiter().GetResult().TrimEnd("`r","`n")
    } finally { $p.Dispose() }
}
function Sh([string]$cmd) { Invoke-Device @('shell',$cmd) }
function Get-PhoneCurrentUser { Sh 'am get-current-user' }
function Test-PhonePathExists([string]$Path) { (Sh "if test -e '$Path'; then echo exists; fi") -eq 'exists' }
function Assert-PhoneNotLinked([string[]]$Paths) { $null=Sh (($Paths | ForEach-Object { "test ! -L '$_'" }) -join ' && ') }
function Read-PhoneFile([string]$Path) { Sh "cat '$Path'" }
function Get-PhoneEntries([string]$Root) { (Sh "cd '$Root' && find . -mindepth 1 -print") -split '\r?\n' | Where-Object { $_ } }
function Get-PhoneEntry([string]$Path) {
    $line=Sh "if test -d '$Path'; then echo dir; elif test -f '$Path'; then sha256sum '$Path'; else exit 1; fi"
    if ($line -ceq 'dir') { return [pscustomobject]@{Kind='dir';Hash=$null} }
    if ($line -cmatch '^([a-f0-9]{64})  ') { return [pscustomobject]@{Kind='file';Hash=$Matches[1]} }
    throw 'invalid phone entry'
}
function New-PhoneDirectory([string]$Path) { $null=Sh "mkdir '$Path'" }
function Write-PhoneMarker([string]$Path,[string]$Token) { $null=Sh "set -C; printf '%s' '$Token' > '$Path'" }
function Push-PhoneFile([string]$Local,[string]$Remote) { $null=Invoke-Device @('push',$Local,$Remote) }
function Move-PhonePath([string]$From,[string]$To) { $null=Sh "test ! -e '$To' && mv '$From' '$To'" }
function Remove-PhoneFile([string]$Path) { $null=Sh "rm '$Path'" }
function Remove-PhoneDirectory([string]$Path) { $null=Sh "rmdir '$Path'" }
function Wake-Phone { $null=Sh 'input keyevent KEYCODE_WAKEUP'; $null=Sh 'wm dismiss-keyguard' }
function Get-Top { Sh 'dumpsys activity activities' | Select-String -Pattern '(?m)^.*(?:topResumedActivity|mResumedActivity):?\s*=?.*?\bu\d+ ([^/ ]+)/' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } }
function Open-App {
    $launcher=(Sh "cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.LAUNCHER $pkg")
    $component=($launcher -split '\r?\n')[-1]; if ($component -cnotmatch '^io\.massdex\.syncshark/[A-Za-z0-9_.$]+$') { throw 'launcher unresolved' }
    $null=Sh "am start -W -n '$component'"
}
function Get-AppTasks {
    $lines=(Sh 'dumpsys activity recents') -split '\r?\n'
    foreach ($line in $lines) { if ($line -match ('(?<![A-Za-z0-9_.])'+[regex]::Escape($pkg)+'(?![A-Za-z0-9_.])') -and $line -match '^\s*\* Recent #\d+: Task\{[^}]*#(\d+)\b') { $Matches[1] } }
}
function Set-AppState($s) {
    switch ($s) {
        Foreground { Open-App }
        Background { Open-App; $null=Sh 'input keyevent KEYCODE_HOME' }
        SwipedAway {
            Open-App; $task=@(Get-AppTasks); if ($task.Count -ne 1) { throw 'cannot isolate app task' }
            $swipe.Method='am stack remove'
            # The remote shell distinguishes an explicit refusal from a transport error/timeout.
            $reply=Sh "if am stack remove $task >/dev/null; then echo removed; else echo refused; fi"
            if ($reply -ceq 'refused') {
                if (@(Get-AppTasks) -notcontains $task[0]) { throw 'task changed after refusal' }
                $swipe.Method='Recents swipe'
                # Launcher3/Quickstep exposes the current task as a dismissible accessibility node.
                $null=Sh 'input keyevent KEYCODE_APP_SWITCH'; Start-Sleep -Milliseconds $PollMs
                $xml=Sh 'uiautomator dump /dev/tty'; $i=$xml.IndexOf('<?xml'); $j=$xml.LastIndexOf('</hierarchy>'); if ($i -lt 0 -or $j -lt $i) {throw 'recents UI unavailable'}
                $ui=[xml]$xml.Substring($i,$j+'</hierarchy>'.Length-$i); $nodes=@($ui.SelectNodes('//node') | Where-Object { $_.'resource-id' -match ':id/task_view$' -and $_.'content-desc' -ieq 'Sync Shark' })
                if ($nodes.Count -ne 1 -or $nodes[0].bounds -notmatch '^\[(\d+),(\d+)\]\[(\d+),(\d+)\]$') { throw 'cannot positively identify recent card' }
                $x=[int](([int]$Matches[1]+[int]$Matches[3])/2); $y=[int](([int]$Matches[2]+[int]$Matches[4])/2); $null=Sh "input swipe $x $y $x 0"
            } elseif ($reply -cne 'removed') { throw 'unconfirmed removal command' }
            Start-Sleep -Milliseconds $PollMs
            if (@(Get-AppTasks).Count) {throw 'app task still present'}
        }
        ScreenOff { Open-App; $null=Sh 'input keyevent KEYCODE_SLEEP'; Start-Sleep -Milliseconds $PollMs }
        AfterReboot {
            $old=Sh 'cat /proc/sys/kernel/random/boot_id'; $null=Invoke-Device @('reboot'); $clock=[Diagnostics.Stopwatch]::StartNew()
            do { Start-Sleep -Milliseconds $PollMs; try {
                if ((Sh 'getprop sys.boot_completed') -eq '1' -and (Sh 'cat /proc/sys/kernel/random/boot_id') -ne $old -and (Sh 'cmd user is-user-unlocked 0') -eq 'true') { return }
            } catch {} } while ($clock.Elapsed.TotalSeconds -lt $TimeoutSec); throw 'boot or user unlock timed out'
        }
        ForceStopped { Open-App; $null=Sh "am force-stop $pkg" }
    }
}
function Assert-AppState($s) {
    switch ($s) {
        Foreground {
            if ($pkg -notin @(Get-Top)) { throw 'app not foreground' }
            if ((Sh 'dumpsys power') -notmatch '(?m)^\s*mStayOn=true\s*$') { throw 'phone not staying awake' }
        }
        Background { $top=@(Get-Top); if (!$top -or $pkg -in $top -or !@(Get-AppTasks).Count) {throw 'background state not observed'} }
        SwipedAway { if (@(Get-AppTasks).Count -or (Sh "dumpsys package $pkg") -notmatch '(?m)User 0:.*\bstopped=false\b') { throw 'task removal not observed' } }
        ScreenOff { if ((Sh 'dumpsys power') -notmatch '(?m)^\s*mWakefulness=(?:Asleep|Dozing)\s*$') {throw 'sleep not observed'} }
        AfterReboot { if ($pkg -in @(Get-Top)) {throw 'app opened after reboot'} }
        ForceStopped { if ((Sh "dumpsys package $pkg") -notmatch '(?m)User 0:.*\bstopped=true\b') { throw 'force stop not observed' } }
    }
}

# Split from Invoke-AwakeArm so the caller reports a failed preflight read as its own phase.
function Read-StayAwakeSetting {
    $key='stay_on_while_plugged_in'; $prior=Sh "settings get global $key"
    if ($prior -cnotmatch '^(?:null|[0-9]+)$') { throw 'cannot read stay-awake setting' }
    [pscustomobject]@{ Key=$key; Prior=$prior }
}
function Invoke-AwakeArm($arm,$setting) {
    try {
        $null=Sh 'svc power stayon true'; Invoke-Arm $arm
    } finally {
        if ($setting.Prior -ceq 'null') { $null=Sh "settings delete global $($setting.Key)" }
        else { $null=Sh "settings put global $($setting.Key) $($setting.Prior)" }
        if ((Sh "settings get global $($setting.Key)") -cne $setting.Prior) { throw 'stay-awake setting not restored' }
    }
}
