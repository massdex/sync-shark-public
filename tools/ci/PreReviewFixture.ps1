# Requires: Windows, PowerShell 7 (pwsh on PATH), git, Python 3.10+; dot-sourced by Test-PreReview.ps1.
# Fixtures of the pre-review gate: processes, evidence, ratchet output, citations and owners.
function Assert-True {
    param([bool]$Condition, [string]$Message)
    $script:Assertions++
    if (-not $Condition) { throw "SELF-TEST FAILED: $Message" }
}

function New-FixtureRepo {
    param([string]$Path)
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
    Invoke-Git -Root $Path -ArgumentList @('init') | Out-Null
    Invoke-Git -Root $Path -ArgumentList @('config', 'user.email', 'selftest@example.invalid') | Out-Null
    Invoke-Git -Root $Path -ArgumentList @('config', 'user.name', 'Self Test') | Out-Null
}
function Commit-Fixture {
    param([string]$Path, [string]$Message)
    Invoke-Git -Root $Path -ArgumentList @('add', '-A') | Out-Null
    Invoke-Git -Root $Path -ArgumentList @('commit', '-m', $Message, '--no-gpg-sign') | Out-Null
    (Invoke-Git -Root $Path -ArgumentList @('rev-parse', 'HEAD')).Trim()
}
function Invoke-Python {
    param([string]$Root, [string[]]$Arguments)
    Invoke-Native -FileName 'python' -Arguments ('-I ' + (($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')) -WorkingDirectory $Root
}
function New-RegistryJson {
    param([string]$RegistryText, [string]$Path)
    $index = Get-CheckRegistryIndex -Text $RegistryText
    $methods = @{}
    foreach ($key in $index.Methods.Keys) { $methods[$key] = @($index.Methods[$key]) }
    ($methods | ConvertTo-Json -Compress) | Set-Content -LiteralPath $Path -Encoding utf8
    $Path
}

function Test-ProcessFixtures {
    param([string]$temp)
    # The direct child exits; only its descendant owns the output pipe. Its own
    # bounded wait releases the pipe even if the runner regresses to waiting for EOF.
    @'
import subprocess, sys
subprocess.Popen([sys.executable, '-I', '-c', 'import threading; threading.Event().wait(8)'],
                 stdout=sys.stdout, stderr=sys.stderr)
'@ | Set-Content (Join-Path $temp 'pipe.py')
    $psi = [System.Diagnostics.ProcessStartInfo]::new('python', '-I pipe.py')
    $psi.WorkingDirectory = $temp
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $pipeParent = [System.Diagnostics.Process]::Start($psi)
    try {
        # Start the deadline only when the descendant alone holds the pipes, not during Python startup.
        $pipeParent.WaitForExit()
        Assert-True ($pipeParent.ExitCode -eq 0) 'The direct child exited successfully after spawning the pipe holder'
        $blocked = Wait-NativeProcess $pipeParent -TimeoutSeconds 2
        Assert-True ($blocked.TimedOut -and $blocked.ExitCode -ne 0) 'An inherited output pipe cannot outlive the command deadline'
    } finally { $pipeParent.Dispose() }
}

function Test-PublicationFixtures {
    param([string]$temp, [string]$ToolsRoot)
    $mirror = New-Item -ItemType Directory -Force (Join-Path $temp 'tools/public-mirror')
    foreach ($name in 'Test-ExportMutations','Test-SyncSharkReleasePublication','Test-ReleaseRuntimePack') {
        Set-Content (Join-Path $mirror "$name.ps1") @'
param([string]$ScratchRoot)
$name = [IO.Path]::GetFileNameWithoutExtension($PSCommandPath)
if ($name -eq 'Test-ExportMutations') {
    New-Item -ItemType Directory -Force $ScratchRoot | Out-Null
    Set-Content (Join-Path $ScratchRoot 'result.txt') 'witness'
}
Add-Content (Join-Path $PSScriptRoot 'calls') $name
if ($name -eq 'Test-SyncSharkReleasePublication') { exit 1 }
'@
    }
    & pwsh -NoProfile -File "$ToolsRoot/Test-PreReview.ps1" -PublicationSelfTest -Repo $temp -ScratchRoot $temp
    Assert-True ($LASTEXITCODE -ne 0) 'An offline publication failure reaches the caller'
    $calls = Get-Content (Join-Path $mirror 'calls')
    Assert-True (($calls -join ',') -ceq 'Test-ExportMutations,Test-SyncSharkReleasePublication,Test-ReleaseRuntimePack') 'All three publication controls run once despite a failure'
    Assert-True (@(Get-ChildItem "$temp/publication-*/result.txt").Count -eq 1) 'Mutation witness retained under ScratchRoot'
}

# The strict gate accepts only a complete run of the registry that is in the tree.
function Test-CoreEvidenceFixtures {
    param([string]$ToolsRoot)
    Assert-True (-not (Test-CoreRunnerEvidence @('CoreLayoutChecks') 'NOT IMPLEMENTED CoreLayoutChecks')) 'A stub cannot satisfy the strict gate'
    Assert-True (-not (Test-CoreRunnerEvidence @('CoreLayoutChecks') 'PASS DifferentChecks')) 'An unrelated result cannot cover a registered core check'
    foreach ($case in @(
        @{ Output = "PASS A`nPASS B"; Ok = $true; Name = 'the complete share' },
        @{ Output = 'PASS A'; Ok = $false; Name = 'a share with one name missing' },
        @{ Output = "PASS A`nPASS A"; Ok = $false; Name = 'a name repeated in place of another' },
        @{ Output = "PASS A`nPASS B`nPASS B"; Ok = $false; Name = 'a complete share with one name twice' },
        @{ Output = "PASS A`nNOT RUN B: reason"; Ok = $false; Name = 'a check that could not run' },
        @{ Output = "PASS A`nPASS B`nNOT RUN C: reason"; Ok = $false; Name = 'a complete share plus a check that could not run' }
    )) {
        Assert-True ((Test-CoreRunnerEvidence @('A', 'B') $case.Output) -eq $case.Ok) "core evidence: $($case.Name) gives $($case.Ok)"
    }
    Assert-True (-not (Test-CoreEvidenceRequired $false $true $true)) 'core evidence: the core job proves it for the static fence in CI'
    Assert-True (Test-CoreEvidenceRequired $false $true $false) 'core evidence: the static fence outside CI still lacks it'
    Assert-True (Test-CoreEvidenceRequired $true $true $true) 'core evidence: -RunTests always needs it'
    Test-CoreMatrixFixtures ([IO.File]::ReadAllText((Join-Path $ToolsRoot '../.github/workflows/sync-shark-ci.yml')).ReplaceLineEndings("`n"))
    $registry = [IO.File]::ReadAllText((Join-Path $ToolsRoot '../core/SyncShark.Core.Tests/CheckRegistry.cs'))
    $registered = @((Get-CheckRegistryIndex -Text $registry).Groups.Keys)
    foreach ($check in (Get-MandatoryCoreGroups)) { Assert-True ($registered -ccontains $check) "The mandatory check $check is registered" }
    Write-Host "CORE EVIDENCE FIXTURES PASS  assertions: $script:Assertions"
}

# Each edit would leave part of the registry unrun, or unproved, in a run whose remaining jobs are green.
function Test-CoreMatrixFixtures {
    param([string]$Workflow)
    Assert-CoreMatrix $Workflow
    foreach ($case in @(
        @{ Name = 'a part is missing'; Old = "part: ['1/2', '2/2']"; New = "part: ['1/2']" },
        @{ Name = 'a part is repeated'; Old = "part: ['1/2', '2/2']"; New = "part: ['1/2', '1/2']" },
        @{ Name = 'an image is missing'; Old = 'os: [windows-latest, windows-11-arm]'; New = 'os: [windows-latest]' },
        @{ Name = 'a combination is excluded'; Old = "part: ['1/2', '2/2']`n"; New = "part: ['1/2', '2/2']`n        exclude: [{ os: windows-11-arm, part: '2/2' }]`n" },
        @{ Name = 'the image is fixed'; Old = 'runs-on: ${{ matrix.os }}'; New = 'runs-on: windows-latest' },
        @{ Name = 'the part is fixed'; Old = 'CORE_PART: ${{ matrix.part }}'; New = "CORE_PART: '1/2'" },
        @{ Name = 'the runner is given another part'; Old = '--part $env:CORE_PART'; New = '--part 1/2' },
        @{ Name = 'a step is conditional'; Old = "      - name: Run this part of the core checks`n"; New = "      - name: Run this part of the core checks`n        if: matrix.part == '1/2'`n" },
        @{ Name = 'a failure is allowed'; Old = "      - name: Run this part of the core checks`n"; New = "      - name: Run this part of the core checks`n        continue-on-error: true`n" }
    )) {
        $edited = $Workflow.Replace($case.Old, $case.New)
        Assert-True ($edited -cne $Workflow) "core matrix: the edit for '$($case.Name)' applies"
        $refusal = $null
        try { Assert-CoreMatrix $edited } catch { $refusal = $_.Exception.Message }
        Assert-True ($null -ne $refusal) "core matrix: refused when $($case.Name)"
        Write-Host "CORE MATRIX refused: $($case.Name) -> $refusal"
    }
}

function Test-RatchetOutputFixtures {
    # The real ratchet format has no pipe after NEW/GROWN; any
    # current verdict settles its NEW/GROWN row.
    $ratchetText = @'
NEW src/A.cs | file-size |  | 400
REVIEW REQUIRED | src/A.cs | file-size |  |  | ~hash
REVIEW SPLIT-PENDING | src/B.cs | file-size |  |  | ~hash
NEW src/C.cs | class-size | C | declaration-000001 | 500
GROWN @total | magic-tunables | 1325 -> 1394
REGISTER review required: src/A.cs (update its section or record a content-bound review reason)
REGISTER review required: src/B.cs (update its section or record a content-bound review reason)
'@
    $parsed = Convert-RatchetOutput -Text $ratchetText -TouchedPaths @('src/A.cs', 'src/C.cs')
    Assert-True ($parsed.Rows.Count -eq 2) 'ratchet rows: A deduped, C new'
    Assert-True (@($parsed.Rows | Where-Object { $_.Path -eq 'src/A.cs' -and $_.Category -eq 'file-size' }).Count -eq 1) 'required row deduped'
    Assert-True (@($parsed.Rows | Where-Object { $_.Path -eq 'src/B.cs' }).Count -eq 0) 'current verdict and untouched path ignored'
    Assert-True ($parsed.Register.Count -eq 1) 'register row only for the touched path'
    Assert-True (@($parsed.Rows | Where-Object { $_.Path -eq '@total' }).Count -eq 0) 'repository total is not a lane row'
    Assert-True (@($parsed.Totals | Where-Object { $_.Path -eq '@total' -and $_.Category -eq 'magic-tunables' }).Count -eq 1) 'repository total row is parsed'
    $nonSize = @'
NEW src/C.cs | top-level-types |  | 2
'@
    $nonSizeParsed = Convert-RatchetOutput -Text $nonSize -TouchedPaths @('src/C.cs')
    Assert-True ($nonSizeParsed.Rows.Count -eq 1) 'a real non-size NEW row is parsed'
    Assert-True ($nonSizeParsed.Rows[0].Category -eq 'top-level-types') 'non-size row keeps its category'
    $grown = @'
GROWN src/C.cs | file-size |  | 100 -> 120
REVIEW SPLIT-PENDING | src/C.cs | file-size |  |  | ~hash
'@
    $grownParsed = Convert-RatchetOutput -Text $grown -TouchedPaths @('src/C.cs')
    Assert-True ($grownParsed.Rows.Count -eq 0) 'current verdict suppresses its GROWN row'
    foreach ($case in @(@{ Code = 0; State = 'PASS' }, @{ Code = 1; State = 'FAIL' }, @{ Code = 2; State = 'INCOMPLETE' }, @{ Code = 3; State = 'INCOMPLETE' })) {
        Assert-True ((Get-RatchetState $case.Code) -eq $case.State) "ratchet exit $($case.Code) is $($case.State)"
    }
    Assert-True ((Get-MandatoryCheckOutcome -Results @{ ratchet = 'skipped' } -Required @('ratchet')).State -eq 'INCOMPLETE') 'a skipped ratchet is incomplete'
}

# One function over 40 lines on purpose: every case cites the one small repository built at its start.
function Test-CitationFixtures {
    param([string]$temp)
    # A throwaway two-commit repo for the git-backed fixtures.
    $repo = Join-Path $temp 'repo'
    New-Item -ItemType Directory -Path (Join-Path $repo 'core') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $repo 'a') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $repo 'b') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $repo 'core/Old.cs') -Value @(
        'namespace N;', '', 'public class Vanishing', '{', '    public void Foo(int a) { }', '    public void Moved() { }', '}') -NoNewline:$false
    $sampleLines = @('namespace N;', 'public class Sample', '{', '    public void Target() { }')
    $sampleLines += @('', '', '', '', '', '    // Alpha', '    public void Alpha() { }', '', '', '    public void Beta() { }', '', '}')
    Set-Content -LiteralPath (Join-Path $repo 'Sample.cs') -Value $sampleLines -NoNewline:$false
    Set-Content -LiteralPath (Join-Path $repo 'a/Dup.cs') -Value @('public void Target() { }') -NoNewline:$false
    Set-Content -LiteralPath (Join-Path $repo 'b/Dup.cs') -Value @('public void Target() { }') -NoNewline:$false
    Invoke-Git -Root $repo -ArgumentList @('init') | Out-Null
    Invoke-Git -Root $repo -ArgumentList @('config', 'user.email', 'selftest@example.invalid') | Out-Null
    Invoke-Git -Root $repo -ArgumentList @('config', 'user.name', 'Self Test') | Out-Null
    Invoke-Git -Root $repo -ArgumentList @('add', '-A') | Out-Null
    Invoke-Git -Root $repo -ArgumentList @('commit', '-m', 'base', '--no-gpg-sign') | Out-Null
    $baseCommit = (Invoke-Git -Root $repo -ArgumentList @('rev-parse', 'HEAD')).Trim()
    Set-Content -LiteralPath (Join-Path $repo 'core/Old.cs') -Value @(
        'namespace N;', '', 'public class Keep', '{', '    public void Foo(int a, int b) { }', '}') -NoNewline:$false
    Set-Content -LiteralPath (Join-Path $repo 'core/New.cs') -Value @('namespace N;', '', 'public class Fresh { }') -NoNewline:$false
    Invoke-Git -Root $repo -ArgumentList @('add', '-A') | Out-Null
    Invoke-Git -Root $repo -ArgumentList @('commit', '-m', 'head', '--no-gpg-sign') | Out-Null
    $headCommit = (Invoke-Git -Root $repo -ArgumentList @('rev-parse', 'HEAD')).Trim()

    # --name-status parsing.
    $changedFiles = @(Get-ChangedFiles -Root $repo -BaseCommit $baseCommit -HeadCommit $headCommit)
    Assert-True (@($changedFiles | Where-Object { $_.Path -eq 'core/Old.cs' -and $_.Status -eq 'M' }).Count -eq 1) 'name-status modified'
    Assert-True (@($changedFiles | Where-Object { $_.Path -eq 'core/New.cs' -and $_.Status -eq 'A' }).Count -eq 1) 'name-status added'

    $report = Join-Path $temp 'report.md'
    Set-Content -LiteralPath $report -Value @(
        '`Target` at `Sample.cs:4` is right.',
        '`Missing` at `Sample.cs:2` is stale.'
    ) -NoNewline:$false
    $citations = @(Get-StaleCitations -Root $repo -ReportPath $report)
    Assert-True ($citations.Count -eq 1) 'one stale citation'
    Assert-True ($citations[0].Citation -eq 'Sample.cs:2') 'stale citation is the second one'

    # Markdown emphasis around the citation is not part of the file name.
    $bold = Join-Path $temp 'report-bold.md'
    Set-Content -LiteralPath $bold -Value '`Target` see **Sample.cs:4**' -NoNewline:$false
    Assert-True (@(Get-StaleCitations -Root $repo -ReportPath $bold).Count -eq 0) 'bold citation is not a false failure'

    # The range is satisfied only by its last line (12-14, Beta on 14).
    $ranges = Join-Path $temp 'report-ranges.md'
    Set-Content -LiteralPath $ranges -Value @('`Beta` at `Sample.cs:12-14`', '`Beta` at `Sample.cs:10,14`') -NoNewline:$false
    Assert-True (@(Get-StaleCitations -Root $repo -ReportPath $ranges).Count -eq 0) 'range expansion and list citations resolve'

    # Out-of-range line.
    $outside = Join-Path $temp 'report-outside.md'
    Set-Content -LiteralPath $outside -Value '`Alpha` at `Sample.cs:99`' -NoNewline:$false
    $outsideFindings = @(Get-StaleCitations -Root $repo -ReportPath $outside)
    Assert-True ($outsideFindings.Count -eq 1) 'out-of-range citation reported'
    Assert-True ($outsideFindings[0].Reason -like '*out of range*') 'out-of-range reason'

    # Ambiguous file name.
    $ambiguous = Join-Path $temp 'report-ambiguous.md'
    Set-Content -LiteralPath $ambiguous -Value '`Target` at `Dup.cs:1`' -NoNewline:$false
    $ambiguousFindings = @(Get-StaleCitations -Root $repo -ReportPath $ambiguous)
    Assert-True ($ambiguousFindings.Count -eq 1) 'ambiguous file reported'
    Assert-True ($ambiguousFindings[0].Reason -like '*ambiguous*') 'ambiguous reason'

    # An existing file outside the checkout is not read. Its basename
    # Sample.cs is tracked, so without confinement the fallback would resolve it.
    $outsideRoot = Join-Path $temp 'Sample.cs'
    Set-Content -LiteralPath $outsideRoot -Value $sampleLines -NoNewline:$false
    $data = Join-Path $temp 'report-data.md'
    Set-Content -LiteralPath $data -Value ('`Beta` at `' + $outsideRoot + ':14`') -NoNewline:$false
    $dataFindings = @(Get-StaleCitations -Root $repo -ReportPath $data)
    Assert-True ($dataFindings.Count -eq 1) 'a file outside the checkout is not read'
    Assert-True ($dataFindings[0].Reason -like '*not found*') 'outside path reported not found'

    # A base-side citation out of range without the skip is still skipped.
    $baseSide = Join-Path $temp 'report-base.md'
    Set-Content -LiteralPath $baseSide -Value '18bf61719:core/Old.cs:99' -NoNewline:$false
    Assert-True (@(Get-StaleCitations -Root $repo -ReportPath $baseSide).Count -eq 0) 'base-side citation skipped'

    # Check 4: citations verified against a given sha, including a mis-cased path.
    $r4 = Join-Path $temp 'sha'
    New-FixtureRepo -Path $r4
    New-Item -ItemType Directory -Path (Join-Path $r4 'src') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $r4 'src/Cited.cs') -Value @('// header', 'public void Alpha()', 'public void Beta()') -NoNewline:$false
    $r4base = Commit-Fixture -Path $r4 -Message 'base'
    Set-Content -LiteralPath (Join-Path $r4 'src/Cited.cs') -Value @('// header', 'public void Alpha()') -NoNewline:$false
    $r4head = Commit-Fixture -Path $r4 -Message 'head'
    $reportAtBase = Join-Path $temp 'report-at-base.md'
    Set-Content -LiteralPath $reportAtBase -Value '`Beta` at `src/Cited.cs:3`' -NoNewline:$false
    Assert-True (@(Get-StaleCitations -Root $r4 -ReportPath $reportAtBase -Commit $r4base).Count -eq 0) 'citations: resolves against the given base sha'
    Assert-True (@(Get-StaleCitations -Root $r4 -ReportPath $reportAtBase -Commit $r4head).Count -eq 1) 'citations: stale against a later sha where the line is gone'
    $reportMisCased = Join-Path $temp 'report-miscased.md'
    Set-Content -LiteralPath $reportMisCased -Value '`Alpha` at `src/cited.cs:2`' -NoNewline:$false
    Assert-True (@(Get-StaleCitations -Root $r4 -ReportPath $reportMisCased -Commit $r4base).Count -eq 0) 'citations: a mis-cased path resolves in commit mode'
}

function Test-OwnerMapFixtures {
    param([string]$temp)
    # Check 3: ownership map (and the -Owners without -Lane guard).
    $ownersFile = Join-Path $temp 'owners.json'
    Set-Content -LiteralPath $ownersFile -Value '{ "src/Alpha/*.cs": "Lane-A", "src/Beta/**/*.cs": "Lane-B" }' -NoNewline:$false
    $ownPass = @(Get-OwnershipFindings -ChangedFiles @([pscustomobject]@{ Status = 'M'; Path = 'src/Alpha/File.cs' }) -OwnersPath $ownersFile -Lane 'Lane-A')
    Assert-True ($ownPass.Count -eq 0) 'ownership: a path in the lane passes'
    $ownFail = @(Get-OwnershipFindings -ChangedFiles @([pscustomobject]@{ Status = 'M'; Path = 'src/Beta/Deep/File.cs' }) -OwnersPath $ownersFile -Lane 'Lane-A')
    Assert-True ($ownFail.Count -eq 1) 'ownership: another lane path fails (glob ** crosses directories)'
    $ambiguousOwners = Join-Path $temp 'owners-ambiguous.json'
    Set-Content -LiteralPath $ambiguousOwners -Value '{ "src/**/*.cs": "Lane-A", "src/Shared/*.cs": "Lane-B" }' -NoNewline:$false
    $ownAmbiguous = @(Get-OwnershipFindings -ChangedFiles @([pscustomobject]@{ Status = 'M'; Path = 'src/Shared/File.cs' }) -OwnersPath $ambiguousOwners -Lane 'Lane-A')
    Assert-True ($ownAmbiguous.Count -eq 1 -and $ownAmbiguous[0] -like '*several owner globs*') 'ownership: an ambiguous path fails'
    $threw = $false
    try { Assert-OwnerArguments -Owners $ownersFile -Lane '' } catch { $threw = $true }
    Assert-True $threw 'ownership: -Owners without -Lane throws'
}

function Invoke-SelfTest {
    param([string]$ToolsRoot)
    $temp = Join-Path ([IO.Path]::GetTempPath()) ('prereview-selftest-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $temp | Out-Null
    try {
        $checkScript = Join-Path $ToolsRoot 'ci/prereview_checks.py'
        Test-ProcessFixtures $temp
        Test-PublicationFixtures $temp $ToolsRoot
        Test-CoreEvidenceFixtures $ToolsRoot
        Test-RatchetOutputFixtures
        Test-CitationFixtures $temp
        Test-OwnerMapFixtures $temp
        Test-RegistryFixtures
        Test-ReceiptFixtures $temp $checkScript (Join-Path $ToolsRoot 'ci/check-spec-ratchet.py')
        Test-GrowthFixtures $temp $checkScript
        Test-RegistrationFixtures $temp $checkScript
        Write-Host 'SELF-TEST PASS'
        Write-Host "SELF-TEST assertions: $script:Assertions"
    }
    finally { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue }
}
