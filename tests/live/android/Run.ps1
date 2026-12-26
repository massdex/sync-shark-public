# Windows; shell/interpreter: PowerShell 7+ (pwsh). Live tools: adb, authorized Android device, Dropbox desktop client.
function Wait-Trees($side,$source,$peer,[switch]$Hold) {
    $other=if ($side -eq 'Phone') {'Dropbox'} else {'Phone'}; $t=[Diagnostics.Stopwatch]::StartNew()
    do {
        try { $a=Get-Snapshot $side; $b=Get-Snapshot $other } catch {
            # Entries can move between enumeration and hashing. A failed read is never evidence of a hold.
            if ($Hold -or $t.Elapsed.TotalSeconds -ge $TimeoutSec) { throw }
            Start-Sleep -Milliseconds $PollMs; continue
        }
        $ok=(Test-SameTree $source $a) -and (Test-SameTree $peer $b)
        if ($Hold -and !$ok) {throw 'force-stopped endpoints changed unexpectedly'}
        if (!$Hold -and $ok) {return}
        if ($t.Elapsed.TotalSeconds -ge $TimeoutSec) {if ($Hold) {return}; throw 'endpoint convergence timed out'}
        Start-Sleep -Milliseconds $PollMs
    } while ($true)
}
function Invoke-Arm($arm) {
    $name='run-'+[guid]::NewGuid().ToString('N'); $pr="$PhoneRoot/$name"; $dr=Join-Path $DropboxRoot $name
    $swipe=@{Method=$null}; $old=[hashtable]::new([StringComparer]::Ordinal); $reason=$null; $steps=@(Get-Steps)
    try {
        Initialize-Roots; Wake-Phone; Open-App
        # Establish this arm once through the real pair; two locally created roots cannot prove pairing.
        New-PhoneDirectory $pr; $wait=[Diagnostics.Stopwatch]::StartNew()
        while (![IO.Directory]::Exists($dr)) { if ($wait.Elapsed.TotalSeconds -ge $TimeoutSec) { throw 'run folder did not replicate' }; Start-Sleep -Milliseconds $PollMs }
        Wait-Trees Phone $old $old; Set-AppState $arm.State
    } catch { $reason='arm setup or state transition failed: '+(Get-SafeReason $_) }
    foreach ($step in $steps) {
        $elapsed=$null; $holdMs=$null; $detail=$reason; $status='FAIL'
        if (!$reason) { try {
            Assert-AppState $arm.State; $payload=$payloads["$($step.Op)-$($arm.Size)"]; $file=$hash=$null; if ($payload) {$file,$hash=$payload}
            $new=Get-NextTree $old $step $hash; $clock=[Diagnostics.Stopwatch]::StartNew(); Invoke-Step $arm.Side $step $file
            if ($arm.State -eq 'ForceStopped') {
                Wait-Trees $arm.Side $new $old -Hold; Assert-AppState ForceStopped; $holdMs=$clock.ElapsedMilliseconds; Open-App; $clock.Restart()
            }
            Wait-Trees $arm.Side $new $new; $elapsed=$clock.ElapsedMilliseconds
            if ($arm.State -eq 'ForceStopped') { Set-AppState ForceStopped } else { Assert-AppState $arm.State }
            $old=$new; $status='PASS'
        } catch { $detail=Get-SafeReason $_; $reason="prerequisite $($step.Case) $($step.Op) $($step.Path) failed" } }
        $rows.Add([pscustomobject]@{Case=$step.Case; Operation=$step.Op; Path=$step.Path; Side=$arm.Side; State=$arm.State; Bytes=$arm.Size; Status=$status; ConvergeMs=$elapsed; HoldMs=$holdMs; Detail=$detail; Run=$name; SwipeMethod=$swipe.Method})
    }
}
function Get-SafeReason($record) {
    # Only script-owned constant messages are publishable, never adb output or local exceptions.
    if ($record.Exception -is [Management.Automation.RuntimeException] -and $record.Exception.Message -cmatch '^[a-z][a-z -]{1,80}$') {return $record.Exception.Message}; 'fixture or device operation failed'
}
function Add-CleanupRow($arm,$status,$detail) {
    $rows.Add([pscustomobject]@{Case='-'; Operation='-'; Path='-'; Side=$arm.Side; State=$arm.State; Bytes=$arm.Size; Status=$status; ConvergeMs=$null; HoldMs=$null; Detail=$detail; Run='-'; SwipeMethod='-'})
}
function Invoke-Matrix([object[]]$Matrix) {
    $cleanupFailure=$null
    foreach ($arm in $Matrix) {
        if ($arm.State -eq 'Foreground') {
            if ($cleanupFailure) { Add-CleanupRow $arm 'SKIP' ('foreground arm skipped after earlier failure: '+(Get-SafeReason $cleanupFailure)) }
            else {
                $setting=$null
                try { $setting=Read-StayAwakeSetting }
                catch { $cleanupFailure=$_; Add-CleanupRow $arm 'FAIL' ('foreground preflight read failed: '+(Get-SafeReason $cleanupFailure)) }
                if (!$cleanupFailure) { try { Invoke-AwakeArm $arm $setting } catch { $cleanupFailure=$_; Add-CleanupRow $arm 'FAIL' ('foreground cleanup failed: '+(Get-SafeReason $cleanupFailure)) } }
            }
        } else { Invoke-Arm $arm }
        Write-Reports
    }
    if ($cleanupFailure) { throw $cleanupFailure }
}
function Write-Reports {
    $rows | ConvertTo-Json -AsArray | Set-Content -LiteralPath (Join-Path $OutputFolder 'results.json')
    @('# Android endpoint checks','','| Case | Operation | Path | Side | State | Bytes | Status | Convergence ms | Hold ms | Swipe method | Detail |','|---|---|---|---|---|---:|---|---:|---:|---|---|'; foreach ($r in $rows) {
        "| $($r.Case) | $($r.Operation) | $($r.Path) | $($r.Side) | $($r.State) | $($r.Bytes) | $($r.Status) | $($r.ConvergeMs) | $($r.HoldMs) | $($r.SwipeMethod) | $($r.Detail) |"
    }) | Set-Content -LiteralPath (Join-Path $OutputFolder 'results.md')
}
