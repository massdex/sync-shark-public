using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Cli;

internal static class StartupCommand
{
    /// <summary>Sets each start at sign-in that was named, as the switches in Settings do. It fails when another program holds one of the entries; the other is still set.</summary>
    internal static int Run(CliInvocation invocation, string runKey, TextWriter error)
    {
        var exit = CliSyntax.SuccessExitCode;
        foreach (var (option, entry) in new[] { (OptionKeys.Sync, WindowsStartup.Sync), (OptionKeys.Tray, WindowsStartup.Tray) }) {
            if (invocation.Value(option) is not { } choice) continue;
            try {
                entry.Set(choice == PairUpdate.On, runKey);
                LogFiles.Result(invocation.CommandKey, ApiResult.Ok, detail: option + " " + choice);
            } catch (Exception ex) when (ex is not OutOfMemoryException) {
                error.WriteLine(LogFiles.Report(invocation.CommandKey, ex));
                exit = CliSyntax.TransientExitCode;
            }
        }
        return exit;
    }
}
