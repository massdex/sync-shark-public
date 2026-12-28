using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CliSyntax;

namespace SyncShark.Cli;

/// <summary>Routes detached log reads, the diagnostics export, updates, the administrator approval and the start with Windows locally and sends other commands to the host.</summary>
public static class Cli
{
    /// <summary>Use ResourceNames.LogDirectory for detached log reads. Confirmed host absence renders HostNotRunning for a non-log read; never start the host on a read.</summary>
    public static async Task<int> RunAsync(string[] args, ILogFiles files, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var invocation = CliSyntax.Parse(args, out var problem);
        if (invocation is null || !OptionKeys.AcceptsChoice(invocation))
        {
            if (invocation != null && !invocation.IsPreview && !IsRead(invocation.CommandKey)) LogFiles.Result(invocation.CommandKey,ApiResult.Invalid);
            error.WriteLine(problem ?? CliSyntax.Help());
            return UsageExitCode;
        }

        if (invocation.CommandKey == CommandKeys.Logs)
            return await LogRead.ReadAsync(invocation, files, output, ct);

        if (invocation.CommandKey == CommandKeys.Update)
            return await UpdateCommand.RunAsync(invocation, ReleaseUpdates.Default, output, error, ct);

        if (invocation.CommandKey == CommandKeys.DiagnosticsExport)
            return await DiagnosticsCommand.RunAsync(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), null, output, error, ct);

        if (invocation.CommandKey == CommandKeys.SetupApprove)
            return await ApprovalCommand.RunAsync(AdministratorApproval.Installed, error);

        if (invocation.CommandKey == CommandKeys.SettingsStartWithWindows)
            return StartupCommand.Run(invocation, WindowsStartup.RunKey, error);

        Task<(int? ExitCode, bool ReceivedExit)> Send(CancellationToken token) =>
            new HostClient().SendAsync(invocation, output, error, token);
        try { return await ResolveSend(invocation, await Send(ct), output, Send, HostLaunch.StartAsync, ct); }
        catch (Exception e) {
            if (!invocation.IsPreview && !IsRead(invocation.CommandKey)) LogFiles.Result(invocation.CommandKey,ApiResult.Unknown,detail:e.GetType().Name);
            throw;
        }
    }

    /// <summary>Decides a send outcome. A non-null exit is terminal (even a failure, or a lost reply) and is
    /// never replayed; a null exit is definite pre-send absence, where a read renders HostNotRunning and an eligible
    /// command may start the host and send exactly once.</summary>
    public static async Task<int> ResolveSend(CliInvocation invocation, (int? ExitCode, bool ReceivedExit) result,
        TextWriter output,
        Func<CancellationToken, Task<(int? ExitCode, bool ReceivedExit)>> sendAgain,
        Func<CancellationToken, Task<int>> startHost, CancellationToken ct)
    {
        int Terminal((int? ExitCode,bool ReceivedExit) answer) {
            if (!answer.ReceivedExit && !invocation.IsPreview && !IsRead(invocation.CommandKey))
                LogFiles.Result(invocation.CommandKey,answer.ExitCode == null ? ApiResult.NotRunning : ApiResult.Unknown);
            return answer.ExitCode ?? TransientExitCode;
        }
        if (result.ExitCode != null) return Terminal(result);
        if (invocation.CommandKey == CommandKeys.HostStop) { LogFiles.Result(invocation.CommandKey,ApiResult.NotRunning); return SuccessExitCode; }
        if (IsRead(invocation.CommandKey) || invocation.IsPreview) return RenderHostAbsent(output);
        var started = await startHost(ct).ConfigureAwait(false);
        if (started != SuccessExitCode) { LogFiles.Result(invocation.CommandKey,ApiResult.NotRunning); RenderHostAbsent(output); return started; }
        var second = await sendAgain(ct).ConfigureAwait(false);
        return Terminal(second);
    }

    /// <summary>Renders a definitely absent host for a non-log read and reports a non-zero exit.</summary>
    public static int RenderHostAbsent(TextWriter output)
    {
        output.WriteLine(Text.Get(TextKey.HostNotRunning));
        return HostAbsentExitCode;
    }

}
