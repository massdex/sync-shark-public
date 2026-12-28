# Requires: PowerShell 7; no other tool.
# The one reader of the CheckRegistry text format: every new(nameof(<class or method>), <class>.<method>) entry.
function Get-CheckRegistryIndex {
    param([string]$Text)
    # Groups names the registered checks; Methods gives the registration check each callable's groups.
    # Blank // and /* */ comments but keep "..." string literals, so a URL or "/*" inside a string is not a comment.
    $clean = [regex]::Replace($Text, '"(?:[^"\\\n]|\\.)*"|//[^\n]*|/\*[\s\S]*?\*/', {
        param($match)
        if ($match.Value[0] -eq '"') { $match.Value } else { ' ' }
    })
    $groups = [ordered]@{} # Registry order: a part of the core run is chosen by position.
    $methods = @{}
    foreach ($match in [regex]::Matches($clean, 'new\(nameof\((?<label>[\w.]+)\),\s*(?:\(\) => )?(?<class>[\w.]+)\.(?<method>\w+)')) {
        $label = $match.Groups['label'].Value
        $class = $match.Groups['class'].Value
        $token = "$class.$($match.Groups['method'].Value)"
        if ($label -cne $class -and $label -cne $token) { continue }
        $group = $label.Split('.')[-1]
        $groups[$group] = @(@($groups[$group]) + $class | Where-Object { $_ } | Sort-Object -Unique)
        $methods[$token] = @(@($methods[$token]) + $group | Where-Object { $_ } | Select-Object -Unique)
    }
    [pscustomobject]@{ Groups = $groups; Methods = $methods }
}
