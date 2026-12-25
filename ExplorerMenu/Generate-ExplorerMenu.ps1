# Requires Windows and PowerShell 7, run as "pwsh -NoProfile -File" by the Desktop build; in-box cmdlets only.
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$contract = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'contract.json') | ConvertFrom-Json
$text = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../core/SyncShark.Host/Presentation/client-strings.json') | ConvertFrom-Json
$windows = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../core/SyncShark.Host/Presentation/client-strings-windows.json') | ConvertFrom-Json
# JSON string quoting also escapes quotes and backslashes in C and C# string literals.
$key = ConvertTo-Json $contract.ProjectionKey -Compress
$argument = ConvertTo-Json $contract.Argument -Compress
$tray = ConvertTo-Json $contract.TrayArgument -Compress
$title = ConvertTo-Json $text.AppName -Compress
$failure = ConvertTo-Json $windows.ExplorerOpenFailed -Compress
$roots = ConvertTo-Json $contract.RootsValue -Compress
$app = ConvertTo-Json ('!' + $contract.AppId) -Compress
$bytes = ([guid]$contract.ClassId).ToByteArray()
$class = '{{0x{0:x8},0x{1:x4},0x{2:x4},{{{3}}}}}' -f [BitConverter]::ToUInt32($bytes,0),[BitConverter]::ToUInt16($bytes,4),[BitConverter]::ToUInt16($bytes,6),(($bytes[8..15] | ForEach-Object { '0x{0:x2}' -f $_ }) -join ',')
$native = @("#define EXPLORER_KEY L$key", "#define EXPLORER_ROOTS L$roots", "#define EXPLORER_APP L$app", "#define EXPLORER_CLASS $class", "#define EXPLORER_ARGUMENT L$argument", "#define EXPLORER_OPEN_FAILED L$failure", 'static const struct { const WCHAR *id, *label; } entries[] = {', "    {L`"`", L$title},")
$managed = @('namespace Massdex.SyncShark.Desktop;', "internal static class DesktopLaunch { internal const string TrayArgument = $tray; }",'internal static partial class ExplorerHandlers {', "    internal const string Argument = $argument;", '    internal static readonly Dictionary<string,(string Label,Func<ViewModels.ShellViewModel,PairDef,string,bool,Task> Run)> Commands = new(StringComparer.Ordinal) {')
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
