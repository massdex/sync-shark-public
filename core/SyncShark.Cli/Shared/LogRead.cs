using System.Globalization;

namespace SyncShark.Cli.Shared;

/// <summary>Stream one fixed-length snapshot of a local run log without connecting to the host.</summary>
public static class LogRead
{
    public static async Task<int> ReadAsync(CliInvocation invocation, ILogFiles files, TextWriter output, CancellationToken ct)
    {
        var pair = invocation.Value(OptionKeys.Pair);
        var run = invocation.Value(OptionKeys.Run);
        if (pair is null || run is null) return CliSyntax.UsageExitCode;
        var folder = ResourceNames.LogDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var path = files.Resolve(folder, pair, run);
        if (path != null)
        {
            try
            {
                var end = new FileInfo(path).Length;
                var showFiles = invocation.Flag(OptionKeys.ShowFiles);
                long number = 0;
                await foreach (var (line, valid) in files.ReadAsync(path, 0, end, SettingsParser.Load().LogReadBufferBytes, ct))
                {
                    number++;
                    var tab = line?.IndexOf(LogLine.FieldSeparator) ?? -1;
                    if (valid && tab >= 0 && DateTimeOffset.TryParseExact(line.AsSpan(0, tab), LogLine.TimestampFormat,
                        CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && RunEvent.TryParse(line![(tab + 1)..], out var item))
                    {
                        if ((showFiles || item.Kind != RunEventKind.Effect) && LogText.Format(item, at) is { Length: > 0 } text)
                            output.WriteLine(text);
                    }
                    else output.WriteLine(Text.Get(TextKey.HumanMalformedRecord, (TextArg.Value, number.ToString(CultureInfo.InvariantCulture))));
                }
                return CliSyntax.SuccessExitCode;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { /* Same result as an unresolved id. */ }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                output.WriteLine(Text.Get(TextKey.HumanLogUnreadable));
                return CliSyntax.SuccessExitCode;
            }
        }
        output.WriteLine(Text.Get(TextKey.HumanLogNotFound, (TextArg.Pair, LogLine.EscapeDisplay(pair)), (TextArg.Run, LogLine.EscapeDisplay(run))));
        return CliSyntax.SuccessExitCode;
    }
}
