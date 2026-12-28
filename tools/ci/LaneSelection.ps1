# Requires: PowerShell 7; no other tool.
# What kind of run a branch is, for the exporter and the pre-review gate.
function Get-RunKind([string]$Ref) {
    if ($Ref -like 'refs/heads/quick/*') { return 'quick' }
    if ($Ref -eq 'refs/heads/main' -or $Ref -like 'refs/heads/claude-code/v2-*' -or
        $Ref -like 'refs/heads/ci/int-*' -or $Ref -like 'refs/heads/ci/rc-*') { return 'full' }
    return 'lane'
}

function Test-ReleaseComparisonRequired([string]$Ref) {
    -not $Ref -or ((Get-RunKind $Ref) -eq 'full' -and $Ref -notlike 'refs/heads/ci/int-prep-*')
}

# In CI the core job of the same run proves the registry; everywhere else this gate has to.
function Test-CoreEvidenceRequired([bool]$RunTests, [bool]$StaticFence, [bool]$OnRunner) {
    $RunTests -or -not ($StaticFence -and $OnRunner)
}
