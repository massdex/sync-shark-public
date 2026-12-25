#requires -Version 7.0
<#
.SYNOPSIS
    Pre-review gate for a Sync Shark writer branch. Runs the mechanical checks that
    reviewers keep finding by hand and prints PASS, FAIL or INCOMPLETE. It never edits a
    tracked file.

.DESCRIPTION
    Given a base commit and the head commit checked out in -Repo, the gate:
      1. with -RunTests, builds the core test project in Debug once;
      2. with -RunTests or -StaticFence, runs the whole core check registry
         and the documentation and clone comparisons;
      3. runs tools/ci/check-spec-ratchet.py as CI does and reports the size rows
         and structure-debt.md sections that need a refresh for changed product sources;
      3b. runs the deterministic checks in tools/ci (receipt freshness, grown units,
         test registration), each with a file:line;
      3c. with -Owners, fails when the diff touches a path owned by another lane;
      4. with -Report or -Reports, flags file:line citations whose line no longer
         holds the cited symbol (optionally against -CitationsSha);
      5. requires core, documentation and clone evidence, plus the release comparison
         outside advisory CI lanes. Missing mandatory checks exit 2.

    Run this gate on a checkout of the CI run's exact public head.
    The mirror changes source hashes; its temporary export is removed after publication.
      gh run download <run> -R <ci-repository> -n literal-sites --dir <artifact-dir>
      $env:RATCHET_LITERAL_SITES = '<artifact-dir>/literal-sites.jsonl'
      $env:RATCHET_LIVE_TAG, $env:RATCHET_LIVE_COMMIT = '<the two repository variables of the same names>'
    CI is authoritative. Use its same-run artifact; missing or mismatched evidence is INCOMPLETE.

    This is a helper, not a replacement for review: it reports lines to look at.

.PARAMETER Base
    The commit the writer branched from (e.g. the lane's base).

.PARAMETER Head
    The writer's commit. The checkout in -Repo must be at this commit.

.PARAMETER Report
    Optional writer report. File:line citations are checked against the checkout
    unless -CitationsSha is also given.

.PARAMETER Reports
    Optional list of Markdown reports. Their citations are checked against
    -CitationsSha, which defaults to -Head.

.PARAMETER CitationsSha
    The commit to resolve citations against. When omitted, -Report uses the
    checkout and -Reports use -Head.

.PARAMETER Owners
    Optional JSON map of { path glob: owning lane }. With -Lane, a changed path
    owned by another lane fails the gate.

.PARAMETER Lane
    This lane's name, matched against -Owners.

.PARAMETER Controls
    Optional JSON map of { control: { witness: Class.Method, groups: [...] } }.
    Each control's witness check must be registered in one of the groups the
    control is submitted to (its witness group).

.PARAMETER Repo
    The checkout to inspect. Defaults to the repository that contains this script.

.PARAMETER ScratchRoot
    TEMP/TMP/SYNCSHARK_TEST_ROOT for the check processes. Defaults to a folder under
    LOCALAPPDATA so nothing is created at a drive root.

.PARAMETER RunTests
    Build and run the core checks locally. Without it or -StaticFence no test
    runs and the gate returns INCOMPLETE, because mandatory evidence is missing.

.PARAMETER StaticFence
    Use the Release core runner and compiler reports the same CI job built from the exact
    head. Outside that job use -RunTests; an existing binary alone is not build evidence.

.PARAMETER SkipRatchet
    Diagnostic-only skip; always yields INCOMPLETE and exit 2, never clearance.

.PARAMETER PublicationSelfTest
    Run the three offline publication controls locally on Windows; retain mutation witnesses under ScratchRoot.

.PARAMETER SelfTest
    Run the script's own fixtures and exit.

.EXAMPLE
    ./tools/Test-PreReview.ps1 -Base 83440cb0f -Head 45ef755f7 -Report run/report.md

.EXAMPLE
    ./tools/Test-PreReview.ps1 -Base 83440cb0f -Head 45ef755f7 -RunTests
#>
[CmdletBinding()]
param(
    [string]$Base,
    [string]$Head = 'HEAD',
    [string]$Report,
    [string[]]$Reports,
    [string]$CitationsSha,
    [string]$Owners,
    [string]$Lane,
    [string]$Controls,
    [string]$Repo = (Join-Path $PSScriptRoot '..'),
    [string]$ScratchRoot = (Join-Path $env:LOCALAPPDATA 'SyncShark\prereview'),
    [switch]$RunTests,
    [switch]$SkipRatchet,
    [switch]$StaticFence,
    [switch]$SelfTest,
    [switch]$PublicationSelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

foreach ($part in 'MandatoryChecks', 'LaneSelection', 'CheckRegistryIndex', 'PreReviewProcess', 'PreReviewEvidence',
    'PreReviewRatchet', 'PreReviewChecks', 'PreReviewOwnership', 'PreReviewCitations', 'PreReviewFixture',
    'PreReviewCheckFixture') {
    . (Join-Path $PSScriptRoot "ci/$part.ps1")
}
$script:RequiredChecks = @('core', 'doc', 'clone')
$script:CheckResults = @{}
$script:Attention = [System.Collections.Generic.List[string]]::new()
$script:Assertions = 0
$script:Utf8 = [System.Text.UTF8Encoding]::new($false)

if ($PublicationSelfTest) {
    $witness = Join-Path $ScratchRoot ('publication-' + [guid]::NewGuid().ToString('N'))
    Write-Host "Publication witnesses: $witness"
    $failed = @()
    foreach ($test in 'Test-ExportMutations', 'Test-SyncSharkReleasePublication', 'Test-ReleaseRuntimePack') {
        $arguments = if ($test -eq 'Test-ExportMutations') { '-ScratchRoot', $witness }
        & pwsh -NoProfile -File (Join-Path $Repo "tools/public-mirror/$test.ps1") @arguments
        if ($LASTEXITCODE) { $failed += $test }
    }
    if ($failed) { throw "Offline publication controls failed: $($failed -join ', ')" }
    exit 0
}

if ($SelfTest) {
    try {
        Invoke-SelfTest -ToolsRoot $PSScriptRoot
        exit 0
    }
    catch { Write-Host $_.Exception.Message; Write-Host $_.ScriptStackTrace; exit 1 }
}

# ---------------------------------------------------------------- main

if (-not $Base) { throw '-Base is required.' }
$Repo = (Resolve-Path -LiteralPath $Repo).Path
Assert-OwnerArguments -Owners $Owners -Lane $Lane
$ControlsPath = if ($Controls) { (Resolve-Path -LiteralPath $Controls).Path } else { $null }
try { $headFull = (Invoke-Git -Root $Repo -ArgumentList @('rev-parse', $Head)).Trim() }
catch { throw "Cannot resolve head commit '$Head' in $Repo." }
$headAtWorktree = (Invoke-Git -Root $Repo -ArgumentList @('rev-parse', 'HEAD')).Trim()
if ($headFull -ne $headAtWorktree) {
    throw "The checkout is at $headAtWorktree but -Head is $headFull. Run the gate in the head's worktree (or check out that commit)."
}
try { $baseFull = (Invoke-Git -Root $Repo -ArgumentList @('rev-parse', $Base)).Trim() }
catch { throw "Cannot resolve base commit '$Base' in $Repo." }

Write-Host "Pre-review gate"
Write-Host "  repo  : $Repo"
Write-Host "  base  : $baseFull"
Write-Host "  head  : $headFull"
Write-Host ''

$changed = @(Get-ChangedFiles -Root $Repo -BaseCommit $baseFull -HeadCommit $headFull)
$touchedSrc = @($changed | Where-Object { $_.Path -like 'core/*' -and $_.Path -notlike 'core/SyncShark.Core.Tests/*' -and $_.Status -ne 'D' } | ForEach-Object { $_.Path })

# 1. Build: only with -RunTests. The core runner references the product projects.
$onRunner = $env:GITHUB_ACTIONS -eq 'true' -and $env:GITHUB_SHA -ceq $headFull
$configuration = if ($RunTests) { 'Debug' } else { 'Release' }
$buildOk = $StaticFence -and $onRunner
if ($RunTests) {
    $build = Invoke-Native -FileName 'dotnet' -Arguments 'build "core/SyncShark.Core.Tests/SyncShark.Core.Tests.csproj" -c Debug --nologo -p:NoWarn=CA1416' -WorkingDirectory $Repo
    $buildOk = $build.ExitCode -eq 0
    if ($buildOk) { Write-Host 'BUILD PASS  Core + Core.Tests (Debug)' }
    else {
        Write-Host 'BUILD FAIL'
        ($build.Output -split "`n" | Select-Object -Last 25) | ForEach-Object { Write-Host ('  ' + $_) }
        $script:Attention.Add('build failed')
    }
} else {
    Write-Host 'BUILD skipped (only -RunTests builds; CI built its own runner before this step)'
}

# 2. Core registry, documentation and clones.
$registryIndex = Get-CheckRegistryIndex -Text (Get-HeadFileText -Root $Repo -Commit $headFull -Path 'core/SyncShark.Core.Tests/CheckRegistry.cs')
if ($RunTests -or $StaticFence) {
    if ($buildOk) { Invoke-CoreEvidence -Root $Repo -Configuration $configuration -Expected @($registryIndex.Groups.Keys) }
    else { $script:Attention.Add('core evidence requires apphost and DLL from the current build') }
    Invoke-QualityEvidence -Root $Repo -HeadCommit $headFull -BaseCommit $baseFull -OnRunner $onRunner
}

# 3. Spec ratchet and structure register.
if ($SkipRatchet -or -not ($StaticFence -and $onRunner) -or (Test-ReleaseComparisonRequired $env:GITHUB_REF)) {
    $script:RequiredChecks += 'ratchet'
}
$ratchetCompleted = $false
Write-Host ''
if ($SkipRatchet) { Write-Host 'RATCHET skipped (-SkipRatchet); state this in the attached output' }
else {
    $ratchet = Get-RatchetReport -Root $Repo -TouchedPaths $touchedSrc
    if (-not $ratchet.Present) { Write-Host 'RATCHET skipped: tools/ci/check-spec-ratchet.py not present' }
    else {
        $ratchetCompleted = $ratchet.State -in @('PASS', 'FAIL')
        $script:CheckResults['ratchet'] = @{ PASS = 'success'; FAIL = 'failure'; INCOMPLETE = 'incomplete' }[$ratchet.State]
        Write-RatchetReport $ratchet
        if ('ratchet' -in $script:RequiredChecks) {
            if ($ratchet.State -ne 'PASS') { $script:Attention.Add("spec ratchet $($ratchet.State)") }
            if ($ratchet.Rows.Count) { $script:Attention.Add('spec ratchet has size rows needing review') }
            if ($ratchet.Register.Count) { $script:Attention.Add('structure-debt.md receipts are stale for changed product sources') }
        }
    }
}

# 3b. Deterministic checks from tools/ci/prereview_checks.py.
Write-Host ''
$testChanged = @($changed | Where-Object { $_.Status -ne 'D' -and $_.Path -like 'core/SyncShark.Core.Tests/*.cs' }).Count -gt 0
Invoke-MechanicalChecks -Root $Repo -BaseCommit $baseFull -HeadCommit $headFull -Methods $registryIndex.Methods -TestChanged $testChanged -ControlsPath $ControlsPath -RatchetCompleted $ratchetCompleted

# 3c. Ownership of the diff, when a path-glob-to-lane map is supplied.
if ($Owners) {
    Write-Host ''
    $ownership = @(Get-OwnershipFindings -ChangedFiles $changed -OwnersPath $Owners -Lane $Lane)
    if ($ownership.Count -eq 0) { Write-Host "OWNERSHIP  PASS  no changed path is owned by another lane (lane '$Lane')" }
    else {
        Write-Host 'OWNERSHIP  FAIL  the diff touches paths owned by another lane:'
        foreach ($finding in $ownership) { Write-Host "  $finding" }
        $script:Attention.Add('diff touches a path owned by another lane')
    }
}

# 4. Stale line references in the writer's report(s).
$citationReports = @()
if ($Report) { $citationReports += [pscustomobject]@{ Path = $Report; Commit = $CitationsSha } }
foreach ($path in $Reports) { $citationReports += [pscustomobject]@{ Path = $path; Commit = $(if ($CitationsSha) { $CitationsSha } else { $headFull }) } }
foreach ($citationReport in $citationReports) {
    Write-Host ''
    if (-not (Test-Path -LiteralPath $citationReport.Path -PathType Leaf)) { throw "Report not found: $($citationReport.Path)" }
    $citations = @(Get-StaleCitations -Root $Repo -ReportPath $citationReport.Path -Commit $citationReport.Commit)
    $where = if ($citationReport.Commit) { " at $($citationReport.Commit)" } else { '' }
    if ($citations.Count -eq 0) { Write-Host "REPORT  $($citationReport.Path): every file:line citation resolves$where" }
    else {
        Write-Host "REPORT  $($citationReport.Path): stale file:line citations$where (check these):"
        foreach ($finding in $citations) { Write-Host "  report line $($finding.ReportLine): $($finding.Citation)  $($finding.Reason)" }
        $script:Attention.Add('report has stale file:line citations')
    }
}

# 5. Missing mandatory evidence takes precedence; retain all observed failures.
Write-Host ''
$outcome = Get-MandatoryCheckOutcome -Results $script:CheckResults -Required $script:RequiredChecks
if ($outcome.State -eq 'PASS' -and $script:Attention.Count) {
    $outcome.State = 'FAIL'
    $outcome.ExitCode = 1
}
Write-Host "SUMMARY  $($outcome.State)"
foreach ($item in $outcome.Incomplete) { Write-Host "  - mandatory check incomplete: $item" }
foreach ($item in $script:Attention) { Write-Host "  - $item" }
exit $outcome.ExitCode
