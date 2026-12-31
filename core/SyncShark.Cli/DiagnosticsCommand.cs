using SyncShark.Cli.Shared;

namespace SyncShark.Cli;

internal static class DiagnosticsCommand
{
    /// <summary>Saves the retained logs under the app data root to a new file in Downloads, or in the given folder, and prints its path.</summary>
    internal static async Task<int> RunAsync(string root, string? downloads, TextWriter output, TextWriter error, CancellationToken ct)
    {
        try {
            var path = await LogRetention.ExportToAsync(root, downloads ?? ReleaseUpdates.KnownFolder(LogRetention.Downloads), SettingsParser.Load().LogReadBufferBytes, ct);
            LogFiles.Result(CommandKeys.DiagnosticsExport, Shared.Api.ApiResult.Ok);
            output.WriteLine(path);
            return CliSyntax.SuccessExitCode;
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            var reason = LogFiles.Report(CommandKeys.DiagnosticsExport, ex);
            error.WriteLine(reason);
            return CliSyntax.TransientExitCode;
        }
    }
}
