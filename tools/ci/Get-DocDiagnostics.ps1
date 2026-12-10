# Requires: PowerShell 7 with Roslyn, git, .NET SDK build-projects SARIF output; any OS.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Reports, [Parameter(Mandatory)][string]$Output,
      [string[]]$Project, [string]$Root = (Join-Path $PSScriptRoot '../..'))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Root)
$tracked = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard -- '*.cs' ':(exclude,glob)**/.worktrees/**' | ForEach-Object { [void]$tracked.Add($_) }
if ($LASTEXITCODE) { throw 'Cannot list source files.' }
$references = @([Microsoft.CodeAnalysis.SyntaxTree].Assembly.Location, [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree].Assembly.Location,
    'System.Linq','System.Collections','System.Collections.Immutable','System.Text.RegularExpressions')
if (-not ('DocSymbol' -as [type])) { Add-Type -Path "$PSScriptRoot/DocSymbol.cs" -CompilerOptions "/nowarn:1701,1702" -ReferencedAssemblies $references }
$keys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$processed = @()
foreach ($line in (Select-String -Path "$root/SyncShark.sln" -Pattern '= "([^"]+)", "([^"]+\.csproj)"')) {
    $name, $path = $line.Matches[0].Groups[1,2].Value
    if ($Project -and $name -cnotin $Project) { continue }
    $processed += $name
    $xml = [xml](Get-Content -Raw -LiteralPath (Join-Path $root $path.Replace('\','/')))
    $frameworks = $xml.SelectSingleNode('//TargetFramework|//TargetFrameworks').InnerText.Split(';')
    foreach ($framework in $frameworks) {
        $log = Join-Path $Reports "$name.$framework.sarif"
        $defines = [IO.File]::ReadAllLines("$log.defines")
        $options = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithPreprocessorSymbols($defines)
        $trees = @{}
        $sarif = Get-Content -Raw -LiteralPath $log | ConvertFrom-Json -AsHashtable
        if ($sarif.version -ne '2.1.0' -or $sarif.runs.Count -ne 1 -or $sarif.runs[0].results -isnot [array] -or !$sarif.runs[0].results.Count) { throw "Invalid compiler evidence: $log" }
        foreach ($warning in $sarif.runs[0].results) {
            if ($warning.ruleId -notin 'CS1591','CS1570','CS1573','CS1587') { continue }
            $location = $warning.locations[0].physicalLocation
            $uri = [uri]::new($location.artifactLocation.uri,[UriKind]::RelativeOrAbsolute)
            $file = if ($uri.IsAbsoluteUri) { $uri.LocalPath } else { [IO.Path]::GetFullPath([uri]::UnescapeDataString($uri.OriginalString), $root) }
            $relative = [IO.Path]::GetRelativePath($root,$file).Replace('\','/')
            if (!$tracked.Contains($relative)) { throw "Unmatched $($warning.ruleId) source in ${log}: $file" }
            if (!$trees.ContainsKey($file)) { $trees[$file] = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file), $options) }
            $symbol = [DocSymbol]::At($trees[$file],$location.region.startLine,$location.region.startColumn,$warning.ruleId,$warning.message.text)
            if ($null -ne $symbol -and $symbol.Length) {
                [void]$keys.Add((ConvertTo-Json -Compress -InputObject @($name,$warning.ruleId,$symbol,'')))
            }
        }
    }
}
if (!$processed -or @($Project | Where-Object { $_ -and $_ -cnotin $processed }).Count) { throw 'Missing requested solution project.' }
[IO.File]::WriteAllLines($Output,[string[]]$keys)
