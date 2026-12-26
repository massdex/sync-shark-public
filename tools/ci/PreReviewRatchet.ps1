# Requires: PowerShell 7, Python 3.10+ and PreReviewProcess.ps1.
# Runs the spec ratchet and reads its output for the pre-review gate.
function New-RatchetRow {
    param([string]$Path, [string]$Category, [string]$Verdict, [string]$Line)
    $range = [regex]::Match($Line, '(?<old>\d+)\s*->\s*(?<new>\d+)')
    [pscustomobject]@{
        Path     = $Path
        Category = $Category
        Verdict  = $Verdict
        Old      = $(if ($range.Success) { [int]$range.Groups['old'].Value } else { $null })
        New      = $(if ($range.Success) { [int]$range.Groups['new'].Value } else { $null })
    }
}

function Convert-RatchetOutput {
    param([string]$Text, [string[]]$TouchedPaths)
    $rows = [System.Collections.Generic.List[object]]::new()
    $totals = [System.Collections.Generic.List[object]]::new()
    $newRows = [System.Collections.Generic.List[object]]::new()
    $reviewed = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $register = [System.Collections.Generic.List[object]]::new()
    $touched = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($path in $TouchedPaths) { [void]$touched.Add($path) }
    foreach ($line in ($Text -split "`n")) {
        $line = $line.TrimEnd()
        $size = [regex]::Match($line, '^(?:REVIEW\s+(?<verdict>REQUIRED|[A-Z-]+)|(?<status>NEW|GROWN))\s*\|?\s*(?<path>[^|]+?)\s*\|\s*(?<category>[^|]+?)\s*\|')
        $sizePath = if ($size.Success) { $size.Groups['path'].Value.Trim() } else { '' }
        # @total rows are repository-wide; keep them apart from the lane's own rows.
        if ($size.Success -and ($touched.Contains($sizePath) -or $sizePath -eq '@total')) {
            $path = $sizePath
            $category = $size.Groups['category'].Value.Trim()
            if ($size.Groups['verdict'].Success) {
                # Any current verdict settles the row; only REQUIRED needs a refresh.
                [void]$reviewed.Add("$path|$category")
                if ($size.Groups['verdict'].Value.Trim() -eq 'REQUIRED') {
                    $row = New-RatchetRow -Path $path -Category $category -Verdict 'REQUIRED' -Line $line
                    if ($path -eq '@total') { $totals.Add($row) } else { $rows.Add($row) }
                }
            } else {
                $newRows.Add((New-RatchetRow -Path $path -Category $category -Verdict $size.Groups['status'].Value.Trim() -Line $line))
            }
        }
        $reg = [regex]::Match($line, '^REGISTER review required:\s*(?<path>[^\s(]+)\s*(?<reason>.*)$')
        if ($reg.Success -and $touched.Contains($reg.Groups['path'].Value.Trim())) {
            $register.Add([pscustomobject]@{ Path = $reg.Groups['path'].Value.Trim(); Reason = $reg.Groups['reason'].Value.Trim() })
        }
    }
    foreach ($row in $newRows) {
        if ($reviewed.Contains("$($row.Path)|$($row.Category)")) { continue }
        if ($row.Path -eq '@total') { $totals.Add($row) } else { $rows.Add($row) }
    }
    [pscustomobject]@{ Rows = @($rows); Totals = @($totals); Register = @($register) }
}

# Exit 0 passes and 1 names regressions; anything else means missing evidence and grants no clearance.
function Get-RatchetState([int]$ExitCode) {
    switch ($ExitCode) { 0 { 'PASS' } 1 { 'FAIL' } default { 'INCOMPLETE' } }
}

function Get-RatchetReport {
    param([string]$Root, [string[]]$TouchedPaths)
    $script = Join-Path $Root 'tools/ci/check-spec-ratchet.py'
    if (-not (Test-Path -LiteralPath $script -PathType Leaf)) { return [pscustomobject]@{ Present = $false } }
    $run = Invoke-Native -FileName 'python' -Arguments ('-I "' + $script + '"') -WorkingDirectory $Root
    $parsed = Convert-RatchetOutput -Text $run.Output -TouchedPaths $TouchedPaths
    $summary = ($run.Output -split "`n" | Where-Object { $_ -match '^(PASS|FAIL) regressions=' } | Select-Object -Last 1)
    [pscustomobject]@{
        Present   = $true
        Text      = $run.Output
        State     = Get-RatchetState $run.ExitCode
        Rows      = $parsed.Rows
        Totals    = $parsed.Totals
        Register  = $parsed.Register
        Summary   = "$summary".Trim()
    }
}

function Write-RatchetReport([object]$Ratchet) {
    Write-Host "RATCHET $($Ratchet.State)  $($Ratchet.Summary)"
    $Ratchet.Text -split "`n" | Where-Object { $_ -match '^(TRUSTED RELEASE|POLICY REVIEW|NEW FINDING|UNREVIEWED|INCOMPLETE:|FAIL )' } | ForEach-Object { Write-Host $_ }
    if ($Ratchet.Rows.Count -eq 0) { Write-Host '  size rows        : none for changed product sources' }
    else {
        Write-Host '  size rows        : refresh the review ledger for'
        foreach ($row in $Ratchet.Rows) { Write-Host "    $($row.Category)  $($row.Path)  ($($row.Verdict))" }
    }
    # Repository totals are printed for context; a non-zero ratchet exit is the failure.
    if ($Ratchet.Totals.Count -gt 0) {
        Write-Host '  repository totals'
        foreach ($row in $Ratchet.Totals) {
            $range = if ($null -ne $row.Old) { "  $($row.Old) -> $($row.New)" } else { '' }
            Write-Host "    $($row.Category)  $($row.Path)$range"
        }
    }
    if ($Ratchet.Register.Count -eq 0) { Write-Host '  register sections: current for changed product sources' }
    else {
        Write-Host '  register sections: refresh these structure-debt.md sections'
        foreach ($row in $Ratchet.Register) { Write-Host "    $($row.Path)  $($row.Reason)" }
    }
}
