# The mandatory layout checks, the core matrix, quality comparisons and completion semantics shared by CI and pre-review.
function Get-MandatoryCoreGroups {
    @('CoreLayoutChecks', 'LiteralsChecks', 'StringsChecks')
}

# A part proves only itself, so the workflow must run every part on both Windows images, always, and expect the part it ran.
function Assert-CoreMatrix([string]$Workflow) {
    $job = [regex]::Match($Workflow.ReplaceLineEndings("`n"), '(?ms)^  core:\n.*?(?=^  \w|\z)').Value
    if ($job -cnotmatch '(?m)^      matrix:\n        os: \[windows-latest, windows-11-arm\]\n        part: \[(?<parts>[^\]\n]+)\]\n    \S') {
        throw 'The core matrix must be both Windows images by the parts, with nothing included or excluded.'
    }
    $parts = @($Matches.parts -split ', ')
    $complete = @(foreach ($number in 1..$parts.Count) { "'$number/$($parts.Count)'" })
    if (($parts -join ', ') -cne ($complete -join ', ')) { throw "The core parts must be $($complete -join ', '), each once." }
    if (@([regex]::Matches($job, '(?m)^ *(?:- )?(?:if|continue-on-error):.*$').Value) -join ';' -cne '    if: *fullCi') { throw 'No core step may be conditional or allowed to fail.' }
    foreach ($line in '    runs-on: ${{ matrix.os }}', '      CORE_PART: ${{ matrix.part }}') {
        if ($job.Split("`n") -cnotcontains $line) { throw "The core job must hold: $($line.Trim())" }
    }
    if ($job -cnotmatch 'SyncShark\.Core\.Tests\.exe \$env:GITHUB_WORKSPACE \$inventory --part \$env:CORE_PART \|' -or
        $job -cnotmatch '\$env:CORE_PART -split' -or $job -cnotmatch 'if \(-not \(Test-CoreRunnerEvidence ') {
        throw 'The core job must run its matrix part and compare the result with the registry.'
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
