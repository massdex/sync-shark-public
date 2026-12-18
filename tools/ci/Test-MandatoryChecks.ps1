#requires -Version 7.0
# Requires: Windows, PowerShell 7 (pwsh on PATH), git, Python 3.10+.
# Enforcement fixtures: run on hosted CI, never build or run product tests.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'MandatoryChecks.ps1')
if (Test-Path "$PSScriptRoot/../../.github/workflows/public-guard-tests.yml") {
    throw 'Publication guard controls must not run against a private checkout on hosted Actions.'
}
$required = @('ratchet', 'layout', 'dependencies', 'literals', 'strings')
foreach ($case in @(
    @{ Result = 'success'; State = 'PASS'; Code = 0 },
    @{ Result = 'failure'; State = 'FAIL'; Code = 1 },
    @{ Result = 'skipped'; State = 'INCOMPLETE'; Code = 2 },
    @{ Result = 'cancelled'; State = 'INCOMPLETE'; Code = 2 },
    @{ Result = $null; State = 'INCOMPLETE'; Code = 2 }
)) {
    foreach ($check in $required) {
        $results = @{}
        foreach ($name in $required) { $results[$name] = 'success' }
        $results[$check] = $case.Result
        $actual = Get-MandatoryCheckOutcome -Results $results -Required $required
        if ($actual.State -ne $case.State -or $actual.ExitCode -ne $case.Code) {
            throw "$check=$($case.Result): expected $($case.State)/$($case.Code), got $actual"
        }
        Write-Host "PASS fixture $check=$($case.Result) -> $($actual.State)/$($actual.ExitCode)"
    }
}
$mixed = Get-MandatoryCheckOutcome -Required $required -Results @{ ratchet = 'failure' }
if ($mixed.State -ne 'INCOMPLETE' -or $mixed.Failed -notcontains 'ratchet') {
    throw 'Incomplete evidence must retain known failures.'
}

# The personal-data check reads every indexed name, documentation included, with a supplied pattern.
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('personal-names-' + [guid]::NewGuid().ToString('N'))
$list = "$fixture-patterns.txt"
$savedList = $env:SYNCSHARK_PRIVATE_LITERALS
try {
    $ci = New-Item -ItemType Directory -Force -Path (Join-Path $fixture 'tools/ci')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'check-personal-literals.ps1'), (Join-Path $PSScriptRoot 'PersonalLiteralScan.cs') -Destination $ci.FullName
    New-Item -ItemType Directory -Path (Join-Path $fixture 'docs') | Out-Null
    Set-Content -LiteralPath (Join-Path $fixture 'docs/neutral-sample-name.md') -Value 'neutral'
    Set-Content -LiteralPath (Join-Path $fixture 'docs/ordinary.md') 'staged-only-marker'
    & git -C $fixture init --quiet
    & git -C $fixture add --all
    Set-Content -LiteralPath (Join-Path $fixture 'docs/ordinary.md') 'worktree-clean'
    $env:SYNCSHARK_PRIVATE_LITERALS = $list
    Push-Location $fixture
    try {
        foreach ($case in @(@{ Pattern = 'neutral-sample-name'; Code = 1 }, @{ Pattern = 'staged-only-marker'; Code = 1 }, @{ Pattern = 'absent-sample-name'; Code = 0 })) {
            Set-Content -LiteralPath $list -Value $case.Pattern
            $diagnostic = & pwsh -NoProfile -File (Join-Path $ci.FullName 'check-personal-literals.ps1') -Staged 2>&1
            if (($diagnostic -join ' ') -like "*$($case.Pattern)*") { throw 'Guard printed the private match.' }
            if ($LASTEXITCODE -ne $case.Code) { throw "Indexed docs name with pattern $($case.Pattern): expected exit $($case.Code), got $LASTEXITCODE." }
        }
    } finally { Pop-Location }
    Write-Host 'PASS fixture: an indexed documentation file name is refused'
} finally {
    $env:SYNCSHARK_PRIVATE_LITERALS = $savedList
    Remove-Item -LiteralPath $fixture, $list -Recurse -Force -ErrorAction SilentlyContinue
}

# Exercise the real entry point as a child process, including its exit status.
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$output = & pwsh -NoProfile -File (Join-Path $repo 'tools/Test-PreReview.ps1') -Repo $repo -Base HEAD -SkipRatchet 2>&1
$code = $LASTEXITCODE
$output | ForEach-Object { Write-Host $_ }
if ($code -ne 2 -or ($output -join "`n") -notmatch 'SUMMARY  INCOMPLETE' -or
    ($output -join "`n") -notmatch 'mandatory check incomplete: ratchet' -or
    ($output -join "`n") -match 'SUMMARY\s+PASS') {
    throw "Skipped ratchet must be INCOMPLETE/2, not PASS (exit $code)."
}
if (($output -join "`n") -match 'CHECK (?:receipt|grown)\s+ERROR|engine omits ''(dependencies|literals|strings)''') {
    throw 'Pre-review prerequisite or effective mandatory selection is incompatible.'
}
Write-Host 'PASS negative fixture: real pre-review -SkipRatchet -> INCOMPLETE/2'
# The expected child exit code must not become the hosted fixture step's exit code.
exit 0
