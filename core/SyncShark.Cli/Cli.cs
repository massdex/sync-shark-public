using SyncShark.Cli.Shared;
using static SyncShark.Cli.Shared.CliSyntax;

namespace SyncShark.Cli;

/// <summary>Routes detached log reads locally and sends other commands to the host.</summary>
public static class Cli
{
    /// <summary>Use ResourceNames.LogDirectory for detached log reads. Confirmed host absence renders HostNotRunning for a non-log read; never start the host on a read.</summary>
    public static async Task<int> RunAsync(string[] args, ILogFiles files, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var invocation = CliSyntax.Parse(args, out var problem);
        if (invocation is null || !OptionKeys.AcceptsChoice(invocation))
        {
            error.WriteLine(problem ?? CliSyntax.Help());
            return UsageExitCode;
        }

        if (invocation.CommandKey == CommandKeys.Logs)
            return await LogRead.ReadAsync(invocation, files, output, ct);

        var result = await new HostClient().SendAsync(args, output, error, ct, waitForHostExit: invocation.CommandKey == CommandKeys.HostStop).ConfigureAwait(false);
        return await ResolveSend(invocation, result, output,
            c => new HostClient().SendAsync(args, output, error, c, waitForHostExit: invocation.CommandKey == CommandKeys.HostStop),
            c => HostClient.StartAsync(c), ct).ConfigureAwait(false);
    }

    /// <summary>Decides a send outcome. A non-null exit is terminal (even a failure, or a lost reply) and is
    /// never replayed; a null exit is definite pre-send absence, where a read renders HostNotRunning and an eligible
    /// command may start the host and send exactly once.</summary>
    public static async Task<int> ResolveSend(CliInvocation invocation, (int? ExitCode, bool ReceivedExit) result,
        TextWriter output,
        Func<CancellationToken, Task<(int? ExitCode, bool ReceivedExit)>> sendAgain,
        Func<CancellationToken, Task<int>> startHost, CancellationToken ct)
    {
        if (result.ExitCode is { } code) return code;
        if (invocation.CommandKey == CommandKeys.HostStop) return SuccessExitCode;
        if (IsRead(invocation.CommandKey)) return RenderHostAbsent(output);
        var started = await startHost(ct).ConfigureAwait(false);
        if (started != SuccessExitCode) { RenderHostAbsent(output); return started; }
        var second = await sendAgain(ct).ConfigureAwait(false);
        return second.ExitCode ?? TransientExitCode;
    }

    /// <summary>Renders a definitely absent host for a non-log read and reports a non-zero exit.</summary>
    public static int RenderHostAbsent(TextWriter output)
    {
        output.WriteLine(Text.Get(TextKey.HostNotRunning));
        return HostAbsentExitCode;
    }

    private static bool IsRead(string key) =>
        key == CommandKeys.Status || key == CommandKeys.Notices || key == CommandKeys.IgnoredNotices || key == CommandKeys.PairsList ||
        key == CommandKeys.PairsExclusions || key == CommandKeys.IgnoresList || key == CommandKeys.OnlineOnlyList;

}
