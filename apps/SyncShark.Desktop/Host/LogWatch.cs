using System.Text.Json;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>The waits of one host session: for the state of the host, and for each log its displays follow.</summary>
internal sealed class LogWatch(LiveHost session)
{
    private CancellationTokenSource? watch;
    internal readonly LogReader Activity = new();
    private IReadOnlyList<LogReader> home = [];

    internal void FollowHome(IReadOnlyList<LogReader> readers)
    {
        if (home.Count == 0 && readers.Count == 0) return;
        StopWatch();
        home = readers;
        RestartWatch();
    }

    internal void Follow(LogReader display, Action<LiveLinesEventArgs>? deliver)
    {
        if (display.Deliver == deliver) return;
        StopWatch();
        display.Deliver = deliver;
        RestartWatch();
    }

    internal void StopWatch()
    {
        watch?.Cancel();
        watch = null;
    }

    internal void RestartWatch()
    {
        if (watch != null || session.Watchable is not { } host) return;
        _ = WatchState(session, session, host.Generation, CancellationTokenSource.CreateLinkedTokenSource(session.Lifetime));
    }

    internal async Task WatchState(IStructuredHost host, IHostClient source, long generation, CancellationTokenSource owner)
    {
        watch = owner;
        var ct = owner.Token;
        Action? notify = null; // Told only after this watch leaves its slot, so a restart it asks for is not refused.
        try
        {
            notify = await WatchDisplays(host, source, generation, ct);
        }
        finally
        {
            if (ReferenceEquals(owner, watch)) watch = null;
            if (ct.IsCancellationRequested) notify = null;
            owner.Cancel();
            owner.Dispose();
            notify?.Invoke();
        }
    }

    internal Task<Action?> WatchDisplays(IStructuredHost host, IHostClient source, long generation, CancellationToken ct)
    {
        LogReader.FollowLogs(host, source, [.. home, Activity], ct);
        return WatchStatus(host, Math.Max(generation, session.Consumed), generation, ct);
    }

    // The state of the host names no log, so this wait is not a followed log. Returns what to tell once it has ended.
    private async Task<Action?> WatchStatus(IStructuredHost host, long seen, long started, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var reply = await host.Call(HostMethods.HostWatch, new Watch(seen) { FollowActivity = true }, ct);
                if (ct.IsCancellationRequested || reply.Status == ApiResult.Unsupported) return null;
                if (!reply.IsOk()) return session.RecoverActivity;
                var wake = ApiExchange.Optional<Wake>(reply) ?? throw FolderChangeText.Unusable(ApiResult.Malformed);
                if (wake.Generation != seen && await session.TakeWake(host, wake, started, ct) is { } notify) return notify;
                seen = wake.Generation;
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException or InvalidDataException or JsonException)
        {
            if (ct.IsCancellationRequested) return null;
            LogFiles.Report(nameof(LogWatch), e);
            return session.RecoverActivity;
        }
        return null;
    }
}
