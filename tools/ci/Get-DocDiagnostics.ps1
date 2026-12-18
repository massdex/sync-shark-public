# Requires: PowerShell 7 with Roslyn, git, .NET SDK build-projects SARIF output; any OS.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Reports, [Parameter(Mandatory)][string]$Output,
      [string[]]$Project, [string]$CaptureRoot = $Reports, [string]$Root = (Join-Path $PSScriptRoot '../..'))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Root)
$tracked = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard -- '*.cs' ':(exclude,glob)**/.worktrees/**' | ForEach-Object { [void]$tracked.Add($_) }
if ($LASTEXITCODE) { throw 'Cannot list source files.' }
$references = @([Microsoft.CodeAnalysis.SyntaxTree].Assembly.Location, [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree].Assembly.Location,
    'System.Linq','System.Collections','System.Collections.Immutable','System.Text.RegularExpressions')
if (-not ('DocSymbol' -as [type])) { Add-Type -Path "$PSScriptRoot/DocSymbol.cs" -CompilerOptions "/nowarn:1701,1702" -ReferencedAssemblies $references }
$keys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$unmatched = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$props = [xml](Get-Content -Raw -LiteralPath "$root/Directory.Build.props")
$docWarnings = $props.SelectSingleNode('/Project/PropertyGroup/DocumentationWarningIds').InnerText.Split(';')
$processed = @()
foreach ($line in (Select-String -Path "$root/SyncShark.sln" -Pattern '= "([^"]+)", "([^"]+\.csproj)"')) {
    $name, $path = $line.Matches[0].Groups[1,2].Value
    if ($Project -and $name -cnotin $Project) { continue }
    $processed += $name
    $xml = [xml](Get-Content -Raw -LiteralPath (Join-Path $root $path.Replace('\','/')))
    $frameworks = $xml.SelectSingleNode('//TargetFramework|//TargetFrameworks').InnerText.Split(';')
    foreach ($framework in $frameworks) {
        $log = Join-Path $Reports "$name.$framework.sarif"
        $doc = [xml](Get-Content -Raw -LiteralPath (Join-Path $Reports "$name.$framework.xml"))
        if (!$doc.SelectSingleNode('/doc/members')) { throw "Invalid documentation evidence: $name.$framework" }
        $members = $doc.SelectNodes('/doc/members/member')
        $hasEvidence = $false
        foreach ($member in $members) {
            if ($member.name -cnotmatch '^[TMPEF]:') { continue }
            $hasEvidence = $true
            if ($member.name.StartsWith('F:') -or $member.SelectSingleNode('inheritdoc|summary/inheritdoc')) { continue }
            if (!$member.SelectSingleNode('summary[normalize-space(.) or .//see[@cref or @langword] or .//paramref[@name] or .//typeparamref[@name]]')) {
                throw "Missing XML purpose: $($member.name)"
            }
        }
        $defines = [IO.File]::ReadAllLines("$log.defines")
        $options = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithPreprocessorSymbols($defines)
        $trees = @{}
        $sarif = Get-Content -Raw -LiteralPath $log | ConvertFrom-Json -AsHashtable
        if ($sarif.version -ne '2.1.0' -or $sarif.runs.Count -ne 1 -or $sarif.runs[0].results -isnot [array]) { throw "Invalid compiler evidence: $log" }
        foreach ($warning in $sarif.runs[0].results) {
            if ($warning.ruleId -notin $docWarnings) { continue }
            $location = $warning.locations[0].physicalLocation
            $uri = [uri]::new($location.artifactLocation.uri,[UriKind]::RelativeOrAbsolute)
            $file = if ($uri.IsAbsoluteUri) { $uri.LocalPath } else { [IO.Path]::GetFullPath([uri]::UnescapeDataString($uri.OriginalString), $root) }
            $relative = [IO.Path]::GetRelativePath($root,$file).Replace('\','/')
            $fromCapture = [IO.Path]::GetRelativePath($CaptureRoot,$file)
            if (![IO.Path]::IsPathRooted($fromCapture) -and $fromCapture.Split([IO.Path]::DirectorySeparatorChar)[0] -ne '..') { continue }
            if (!$tracked.Contains($relative)) {
                $unmatched[$relative] = "Unmatched $($warning.ruleId) source in ${log}: $file"
                continue
            }
            if (!$trees.ContainsKey($file)) { $trees[$file] = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file), $options) }
            $symbol = [DocSymbol]::At($trees[$file],$location.region.startLine,$location.region.startColumn,$warning.ruleId,$warning.message.text)
            if ($null -ne $symbol -and $symbol.Length) {
                $hasEvidence = $true
                [void]$keys.Add((ConvertTo-Json -Compress -InputObject @($name,$warning.ruleId,$symbol,'')))
            }
        }
        if (!$hasEvidence) { throw "No documentation members or authored warning sites: $name.$framework" }
    }
}
if ($unmatched.Count) {
    # Ask Git once for all generated paths, not once per compiler warning.
    $ignored = (($unmatched.Keys -join [char]0) + [char]0) | git -C $root check-ignore -z --stdin
    foreach ($path in ($ignored -split [char]0)) { [void]$unmatched.Remove($path) }
    if ($LASTEXITCODE -gt 1) { throw 'Cannot classify unmatched compiler sources.' }
    if ($unmatched.Count) { throw ($unmatched.Values -join "`n") }
}
if (!$processed -or @($Project | Where-Object { $_ -and $_ -cnotin $processed }).Count) { throw 'Missing requested solution project.' }
[IO.File]::WriteAllLines($Output,[string[]]$keys)
