# Requires: PowerShell 7, Python 3.10+, git; the caller owns $ScratchRoot and the result lists.
# Runs the deterministic checks of prereview_checks.py for the pre-review gate.
function Test-ShouldRunTests {
    param([bool]$TestChanged, [string]$ControlsPath)
    # Registration is relevant only when a test file changed, but an explicit
    # -Controls must still run its witness check on a src-only lane.
    $TestChanged -or [bool]$ControlsPath
}

function Invoke-PreReviewCheck {
    param([string]$Root, [string]$Check, [string]$BaseCommit, [string]$HeadCommit, [string]$Registry, [string]$Controls)
    $gateScript = Join-Path $PSScriptRoot 'ci/prereview_checks.py'
    $laneScript = Join-Path $Root 'tools/ci/prereview_checks.py'
    # CI runs the lane's ratchet. receipt/grown import the ratchet, so prefer the
    # lane's helper there; registration reads only lane files, so the gate's copy
    # is fine. Fall back either way when one is missing.
    if ($Check -in @('receipt', 'grown') -and (Test-Path -LiteralPath $laneScript -PathType Leaf)) {
        $script = $laneScript
    } elseif (Test-Path -LiteralPath $gateScript -PathType Leaf) {
        $script = $gateScript
    } elseif (Test-Path -LiteralPath $laneScript -PathType Leaf) {
        $script = $laneScript
    } else {
        return $null
    }
    $arguments = '-I "' + $script + '" --check ' + $Check + ' --repo "' + $Root + '"'
    if ($BaseCommit) { $arguments += ' --base ' + $BaseCommit }
    if ($HeadCommit) { $arguments += ' --head ' + $HeadCommit }
    if ($Registry) { $arguments += ' --registry "' + $Registry + '"' }
    if ($Controls) { $arguments += ' --controls "' + $Controls + '"' }
    Invoke-Native -FileName 'python' -Arguments $arguments -WorkingDirectory $Root
}

function Invoke-MechanicalChecks([string]$Root, [string]$BaseCommit, [string]$HeadCommit, [hashtable]$Methods, [bool]$TestChanged, [string]$ControlsPath, [bool]$RatchetCompleted) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'ci/prereview_checks.py') -PathType Leaf) -and
        -not (Test-Path -LiteralPath (Join-Path $Root 'tools/ci/prereview_checks.py') -PathType Leaf)) {
        # A missing helper must never let the summary read PASS.
        Write-Host 'CHECKS skipped: tools/ci/prereview_checks.py not present beside the gate or in this lane'
        $script:Attention.Add('receipt, grown and tests checks skipped (helper not present)')
        return
    }
    New-Item -ItemType Directory -Force -Path $ScratchRoot | Out-Null
    $registryJson = Join-Path $ScratchRoot ('prereview-registry-' + [guid]::NewGuid().ToString('N') + '.json')
    ($Methods | ConvertTo-Json -Compress) | Set-Content -LiteralPath $registryJson -Encoding utf8
    try {
        foreach ($item in @(
            @{ Name = 'receipt'; Label = 'structure-debt receipts match the changed src bytes' },
            @{ Name = 'grown'; Label = 'grown units have a current spec-verdicts.json verdict' },
            @{ Name = 'tests'; Label = 'test check methods are registered' })) {
            $isTests = $item.Name -eq 'tests'  # the ratchet already reports the other two when it completed
            if (-not $isTests -and $RatchetCompleted) {
                Write-Host ("CHECK {0}  skipped: the spec ratchet already reports this" -f $item.Name)
                continue
            }
            if ($isTests -and -not (Test-ShouldRunTests -TestChanged $TestChanged -ControlsPath $ControlsPath)) {
                Write-Host 'CHECK tests  skipped: no core/SyncShark.Core.Tests file changed'
                continue
            }
            $extra = if ($isTests) { @{ Registry = $registryJson; Controls = $ControlsPath } } else { @{} }
            $run = Invoke-PreReviewCheck -Root $Root -Check $item.Name -BaseCommit $BaseCommit -HeadCommit $HeadCommit @extra
            if ($run.ExitCode -eq 0) { Write-Host ("CHECK {0}  PASS  {1}" -f $item.Name, $item.Label); continue }
            if ($run.ExitCode -eq 2) {
                Write-Host ("CHECK {0}  ERROR  {1}" -f $item.Name, $item.Label)
                ($run.Output -split "`n" | Select-Object -Last 5) | ForEach-Object { Write-Host ('  ' + $_) }
                $script:Attention.Add("$($item.Name) check could not run")
                continue
            }
            Write-Host ("CHECK {0}  FAIL  {1}" -f $item.Name, $item.Label)
            foreach ($line in ($run.Output -split "`n")) { if ($line.Trim()) { Write-Host ('  ' + $line.TrimEnd()) } }
            $script:Attention.Add($item.Label)
        }
    } finally { Remove-Item -LiteralPath $registryJson -Force -ErrorAction SilentlyContinue }
}
