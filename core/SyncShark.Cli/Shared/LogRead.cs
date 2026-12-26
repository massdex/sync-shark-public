using System.Globalization;
using System.Text.Json;

namespace SyncShark.Cli.Shared;

/// <summary>Stream one fixed-length snapshot of a local run log without connecting to the host.</summary>
public static class LogRead
{
    /// <summary>Prints the log the command names and returns the exit code.</summary>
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
                var end = files.Length(path);
                var showFiles = invocation.Flag(OptionKeys.ShowFiles);
                long number = 0;
                await foreach (var (line, valid) in files.ReadAsync(path, 0, end, SettingsParser.Load().LogReadBufferBytes, ct))
                {
                    number++;
                    if (valid && line == null) continue;
                    var parsed = RunEvent.TryParseStored(line, out var at, out var item);
                    if (valid && parsed && !showFiles && item.Kind == RunEventKind.Effect) continue;
                    if (valid && parsed && Rendered(item, at) is { } text)
                    {
                        if (text.Length > 0) output.WriteLine(text);
                    }
                    else output.WriteLine(Text.Get(TextKey.HumanMalformedRecord, (TextArg.Value, number.ToString(CultureInfo.InvariantCulture))));
                }
                return CliSyntax.SuccessExitCode;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { /* Same result as an unresolved id. */ }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                output.WriteLine(Text.Get(TextKey.HumanLogUnreadable));
                return CliSyntax.TransientExitCode;
            }
        }
        output.WriteLine(Text.Get(TextKey.HumanLogNotFound, (TextArg.Pair, LogLine.EscapeDisplay(pair)), (TextArg.Run, LogLine.EscapeDisplay(run))));
        return CliSyntax.TransientExitCode;
    }

    // A run boundary carries a nested record that can be damaged on its own.
    private static string? Rendered(RunEvent item, DateTimeOffset at)
    {
        try { return LogText.Format(item, at); }
        catch (Exception e) when (e is JsonException or FormatException) { return null; }
    }
}
