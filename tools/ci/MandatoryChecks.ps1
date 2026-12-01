# Shared mandatory fence selection and completion semantics for CI and pre-review.
function Get-MandatoryCoreGroups {
    @('CoreLayoutChecks', 'LiteralsChecks', 'StringsChecks')
}

# CLI parity depends on the CLI implementation; these layout checks must already pass.
function Assert-MandatoryCoreLayout([string[]]$Lines) {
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
