# Requires: PowerShell 7; no other tool.
# Compares a change with a map of path globs to owning lanes.
function Convert-GlobToRegex([string]$Glob) {
    $builder = [System.Text.StringBuilder]::new('^')
    $i = 0
    while ($i -lt $Glob.Length) {
        $char = $Glob[$i]
        if ($char -eq '*') {
            if ($i + 1 -lt $Glob.Length -and $Glob[$i + 1] -eq '*') { [void]$builder.Append('.*'); $i += 2; continue }
            [void]$builder.Append('[^/]*'); $i++; continue
        }
        if ($char -eq '?') { [void]$builder.Append('[^/]'); $i++; continue }
        if ($char -eq '{') {
            $end = $Glob.IndexOf('}', $i)
            if ($end -lt 0) { throw "Unclosed glob alternatives: $Glob" }
            $alternatives = $Glob.Substring($i + 1, $end - $i - 1).Split(',') | ForEach-Object { [regex]::Escape($_) }
            [void]$builder.Append('(?:' + ($alternatives -join '|') + ')'); $i = $end + 1; continue
        }
        [void]$builder.Append([regex]::Escape([string]$char)); $i++
    }
    [void]$builder.Append('$')
    $builder.ToString()
}

function Assert-OwnerArguments {
    param([string]$Owners, [string]$Lane)
    if ($Owners -and -not $Lane) { throw '-Lane is required when -Owners is given.' }
}

function Get-OwnershipFindings {
    param([object[]]$ChangedFiles, [string]$OwnersPath, [string]$Lane)
    if (-not $OwnersPath) { return @() }
    # A JSON map of { path glob: owning lane }. The path may be deleted; touching it
    # still crosses the owner. A path matched by two different owners is ambiguous.
    $map = (Get-Content -LiteralPath $OwnersPath -Raw | ConvertFrom-Json).PSObject.Properties
    $findings = [System.Collections.Generic.List[string]]::new()
    foreach ($file in $ChangedFiles) {
        $owners = [System.Collections.Generic.List[string]]::new()
        foreach ($property in $map) {
            if ($file.Path -match (Convert-GlobToRegex -Glob $property.Name)) {
                if (-not $owners.Contains([string]$property.Value)) { $owners.Add([string]$property.Value) }
            }
        }
        if ($owners.Count -gt 1) {
            $findings.Add("$($file.Path) matches several owner globs ($($owners -join ', ')); make the map unambiguous")
        } elseif ($owners.Count -eq 1 -and $owners[0] -ne $Lane) {
            $findings.Add("$($file.Path) is owned by $($owners[0]); this lane is '$Lane' (move the change or get the owner's sign-off)")
        }
    }
    @($findings)
}
