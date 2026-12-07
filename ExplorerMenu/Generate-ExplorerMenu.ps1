param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$native = @('static const struct { const WCHAR *id, *label; } entries[] = {', '    {L"", L"Sync Shark"},')
$managed = @('namespace Massdex.SyncShark.Desktop;', 'internal static partial class ExplorerHandlers {', '    internal static readonly Dictionary<string,(string Label,Func<ViewModels.ShellViewModel,PairDef,string,bool,Task> Run)> Commands = new(StringComparer.Ordinal) {')
$ids = @{}
foreach ($row in [IO.File]::ReadLines((Join-Path $PSScriptRoot 'commands.tsv'))) {
    $fields = $row.Split("`t")
    if ($fields.Count -ne 3) { throw "Invalid command row: $row" }
    $id,$label,$method = $fields
    if ($id -cnotmatch '^[a-z][a-z0-9-]*$' -or $ids.ContainsKey($id) -or $method -cnotmatch '^[A-Za-z_][A-Za-z_0-9]*$' -or !$label -or $label -match '[\x00-\x1f"\\]') { throw "Invalid command row: $row" }
    $ids[$id] = $true
    $native += "    {L`"$id`", L`"$label`"},"
    $managed += "        { `"$id`", (`"$label`", $method) },"
}
[void][IO.Directory]::CreateDirectory($OutputDirectory)
[IO.File]::WriteAllLines((Join-Path $OutputDirectory 'ExplorerCommands.g.h'),[string[]]($native + '};'))
[IO.File]::WriteAllLines((Join-Path $OutputDirectory 'ExplorerCommands.g.cs'),[string[]]($managed + @('    };','}')))
