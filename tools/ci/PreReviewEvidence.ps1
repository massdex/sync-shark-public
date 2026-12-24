# Requires: Windows, PowerShell 7, .NET SDK, Python 3.10+, Node/npm, git; the caller owns $ScratchRoot and the result lists.
# Produces the mandatory core, documentation and clone results of the pre-review gate.
function Test-CoreRunnerEvidence([string[]]$Expected, [string]$Output) {
    $reported = @([regex]::Matches($Output, '(?m)^PASS (\w+)\r?$') | ForEach-Object { $_.Groups[1].Value })
    $expected.Count -gt 0 -and $expected.Count -eq $reported.Count -and -not (Compare-Object $expected $reported -CaseSensitive)
}

# Run the whole registry from the build this gate made or CI just made.
function Invoke-CoreEvidence([string]$Root, [string]$Configuration, [string[]]$Expected) {
    $exe = Join-Path $Root "core/SyncShark.Core.Tests/bin/$Configuration/net10.0-windows/SyncShark.Core.Tests.exe"
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf) -or
        -not (Test-Path -LiteralPath ([IO.Path]::ChangeExtension($exe, '.dll')) -PathType Leaf)) {
        $script:Attention.Add('core evidence requires apphost and DLL from the current build')
        return
    }
    $runRoot = Join-Path $ScratchRoot ([guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Force -Path $runRoot | Out-Null
        $inventory = Join-Path $Root 'core/CLI-CAPABILITIES.md'
        # Twice the slower measured full registry (205 s Release, 194 s Debug with pre-review), rounded to minutes.
        $coreTimeout = [int][TimeSpan]::FromMinutes(7).TotalSeconds
        $run = Invoke-Native -FileName $exe -TimeoutSeconds $coreTimeout -Arguments ('"{0}" "{1}"' -f $Root,$inventory) -WorkingDirectory $Root -Environment @{
            TEMP = $runRoot; TMP = $runRoot; SYNCSHARK_TEST_ROOT = $runRoot
        }
        Write-Host $run.Output
        if ($run.TimedOut) { throw "Core checks timed out after $coreTimeout s" }
        $ok = $run.ExitCode -eq 0 -and (Test-CoreRunnerEvidence $Expected $run.Output)
        $script:CheckResults['core'] = if ($ok) { 'success' } else { 'failure' }
        if (-not $ok) { $script:Attention.Add('core checks failed or did not report the complete registry') }
    } finally { Remove-Item -LiteralPath $runRoot -Recurse -Force -ErrorAction SilentlyContinue }
}

# CI left its compiler reports in the evidence folder; a local run builds them there first.
function Invoke-QualityEvidence([string]$Root, [string]$HeadCommit, [string]$BaseCommit, [bool]$OnRunner) {
    $evidence = if ($OnRunner) { Join-Path $env:RUNNER_TEMP 'quality-ratchets' } else { Join-Path $ScratchRoot ([guid]::NewGuid().ToString('N')) }
    $qualityBase = if ($OnRunner) { $BaseCommit } else { (Invoke-Git -Root $Root -ArgumentList @('merge-base', $HeadCommit, 'origin/main')).Trim() }
    try {
        foreach ($kind in 'doc','clone') {
            try {
                if (!$OnRunner -and $kind -eq 'doc') {
                    & pwsh -NoProfile -File "$Root/tools/ci/build-projects.ps1" -SourceRevision $HeadCommit -DocReports $evidence
                    if ($LASTEXITCODE) { throw 'Full documentation build unavailable.' }
                }
                Invoke-MandatoryQualityRatchet -Kind $kind -Repo $Root -Base $qualityBase -Evidence $evidence
                $script:CheckResults[$kind] = 'success'
            } catch {
                $script:Attention.Add($_.Exception.Message)
                $script:CheckResults[$kind] = 'failure'
            }
        }
    } finally {
        if (!$OnRunner -and (Test-Path -LiteralPath $evidence)) { Remove-Item -LiteralPath $evidence -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
