using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Cli;

internal static class ApprovalCommand
{
    /// <summary>Asks for what is missing of the administrator approval, as the option in Settings does. It fails while something is still missing.</summary>
    internal static async Task<int> RunAsync(AdministratorApproval approval, TextWriter error)
    {
        try {
            if (!await approval.IsMissing(request: true)) {
                LogFiles.Result(CommandKeys.SetupApprove, ApiResult.Ok);
                return CliSyntax.SuccessExitCode;
            }
            LogFiles.Result(CommandKeys.SetupApprove, ApiResult.Refused);
            error.WriteLine(Text.Get(TextKey.RequestFailed));
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            var reason = LogFiles.Report(CommandKeys.SetupApprove, ex);
            error.WriteLine(reason);
        }
        return CliSyntax.TransientExitCode;
    }
}
