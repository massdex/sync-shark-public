using SyncShark.Cli.Shared;

namespace SyncShark.Cli;

internal static class UpdateCommand
{
    internal static async Task<int> RunAsync(CliInvocation invocation, ReleaseUpdates updates, TextWriter output, TextWriter error, CancellationToken ct)
    {
        bool launching = false;
        try {
            ct.ThrowIfCancellationRequested();
            var (offer, message) = await updates.PreviewAsync(ct);
            output.WriteLine(message);
            if (offer != null && invocation.Flag(OptionKeys.Confirm)) {
                launching = true; await updates.DownloadAndLaunchAsync(offer, ct);
                output.WriteLine(Text.Get(TextKey.UpdateLaunched));
            }
            if (!launching && invocation.Flag(OptionKeys.Confirm)) LogFiles.Result(CommandKeys.Update,Shared.Api.ApiResult.Absent);
            return CliSyntax.SuccessExitCode;
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            if (!launching && invocation.Flag(OptionKeys.Confirm)) LogFiles.Result(CommandKeys.Update,ex.GetType().Name);
            var reason = ct.IsCancellationRequested ? ex.Message : ReleaseUpdates.CheckFailure(ex) ?? ex.Message;
            error.WriteLine(reason + ex.Data[TextKey.UpdateCleanup]);
            return CliSyntax.TransientExitCode;
        }
    }
}
