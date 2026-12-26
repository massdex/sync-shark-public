# The mandatory layout checks, quality comparisons and completion semantics shared by CI and pre-review.
function Get-MandatoryCoreGroups {
    @('CoreLayoutChecks', 'LiteralsChecks', 'StringsChecks')
}

# CLI parity depends on the CLI implementation; these layout checks must already pass, and no check may have been unable to run.
function Assert-MandatoryCoreLayout([string[]]$Lines) {
    $notRun = @($Lines -cmatch '^NOT RUN ')
    if ($notRun.Count) { throw "Core checks could not run: $($notRun -join '; ')" }
    foreach ($check in (Get-MandatoryCoreGroups)) {
        if ($Lines -cnotcontains "PASS $check") { throw "Missing mandatory core result: PASS $check" }
    }
}

function Get-MandatoryCheckOutcome {
    param([hashtable]$Results, [string[]]$Required)
    $incomplete = @($Required | Where-Object { $Results[$_] -notin @('success', 'failure') })
    $failed = @($Required | Where-Object { $Results[$_] -eq 'failure' })
    [pscustomobject]@{
        State = $(if ($incomplete.Count) { 'INCOMPLETE' } elseif ($failed.Count) { 'FAIL' } else { 'PASS' })
        ExitCode = $(if ($incomplete.Count) { 2 } elseif ($failed.Count) { 1 } else { 0 })
        Incomplete = $incomplete
        Failed = $failed
    }
}

# Requires: PowerShell 7, locked .NET solution build, Python 3.10+, Node/npm, git.
function Invoke-MandatoryQualityRatchet {
    param([ValidateSet('doc','clone')][string]$Kind, [string]$Repo, [string]$Base, [string]$Evidence)
    $ci = Join-Path $Repo 'tools/ci'
    $report = Join-Path $Evidence $(if ($Kind -eq 'doc') { 'doc-keys.jsonl' } else { 'jscpd-report.json' })
    [void][IO.Directory]::CreateDirectory($Evidence)
    if ($Kind -eq 'doc') {
        & "$ci/Get-DocDiagnostics.ps1" -Reports $Evidence -Output $report
        $instrumented = Join-Path $Evidence 'instrumented'
        & "$ci/Get-DocDiagnostics.ps1" -Reports $instrumented -CaptureRoot $Evidence -Output "$instrumented/keys.jsonl" -Project 'SyncShark.Android'
        [IO.File]::AppendAllLines($report,[IO.File]::ReadLines("$instrumented/keys.jsonl"))
    } else {
        # A silent scan must not reuse a report left by an earlier run.
        [IO.File]::WriteAllText($report, '')
        $tool = Join-Path $ci 'clone'
        & npm ci --prefix $tool --ignore-scripts --no-audit --no-fund
        if ($LASTEXITCODE) { throw 'Locked clone-detector installation failed.' }
        # Roslyn source offsets are Int32; do not let jscpd silently skip compiler-sized sources at its lower defaults.
        $sourceLimit = [int]::MaxValue
        $globRoot = $Repo.Replace([IO.Path]::DirectorySeparatorChar, '/')
        & node "$tool/node_modules/jscpd/bin/jscpd" --max-lines $sourceLimit --max-size "${sourceLimit}b" --config "$tool/.jscpd.json" --output $Evidence "$globRoot/core" "$globRoot/apps" "$globRoot/tests" "$globRoot/Installer" "$globRoot/ExplorerMenu" "$globRoot/tools"
        if ($LASTEXITCODE) { throw 'Clone scan failed.' }
    }
    & python -I "$ci/check-quality-ratchet.py" $Kind $report --base $Base --measured "$Evidence/$Kind-measured.jsonl"
    if ($LASTEXITCODE) { throw "$Kind ratchet failed." }
}
