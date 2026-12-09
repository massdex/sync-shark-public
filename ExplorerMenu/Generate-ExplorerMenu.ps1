param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$contract = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'contract.json') | ConvertFrom-Json
$text = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../core/SyncShark.Host/Presentation/desktop-strings.json') | ConvertFrom-Json
# JSON string quoting also escapes quotes and backslashes in C and C# string literals.
$key = ConvertTo-Json $contract.ProjectionKey -Compress
$argument = ConvertTo-Json $contract.Argument -Compress
$title = ConvertTo-Json $text.AppName -Compress
$failure = ConvertTo-Json $text.ExplorerOpenFailed -Compress
$native = @("#define EXPLORER_KEY L$key", "#define EXPLORER_ARGUMENT L$argument", "#define EXPLORER_OPEN_FAILED L$failure", 'static const struct { const WCHAR *id, *label; } entries[] = {', "    {L`"`", L$title},")
$managed = @('namespace Massdex.SyncShark.Desktop;', 'internal static partial class ExplorerHandlers {', "    internal const string Argument = $argument;", '    internal static readonly Dictionary<string,(string Label,Func<ViewModels.ShellViewModel,PairDef,string,bool,Task> Run)> Commands = new(StringComparer.Ordinal) {')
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
