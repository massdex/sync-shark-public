namespace Massdex.SyncShark.Desktop.Host;

/// <summary>The one log subscription of a host session: where its displays read, which logs they may follow and the running watch.</summary>
internal sealed class LogWatch(LiveHost session)
{
    private CancellationTokenSource? watch;
    internal readonly LogReader Activity = new();
    private IReadOnlyList<(RunLines Target, LogReader Reader)> home = [];
    private IReadOnlyDictionary<string, RunLines> runTargets = new Dictionary<string, RunLines>();
    private LogReader? Active => Activity.Deliver != null && Activity.Log != null ? Activity : null;

    internal void FollowHome(IReadOnlyList<(RunLines Target, LogReader Reader)> readers)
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

    // Rebuilt at each full status read: the current logs, and a replaced log the tray is still reading to its end.
    internal void TrackLogs(IReadOnlyList<PairInfo> rows)
    {
        var targets = new Dictionary<string, RunLines>();
        if (Activity.Log is { } followed && runTargets.TryGetValue(followed, out var target)) targets[followed] = target;

        foreach (var pair in rows)
        {
            if (pair.CurrentLog is { } log) targets[log] = new(pair.Definition.Id, log, ShowFiles: true);
        }

        runTargets = targets;
    }

    internal async Task WatchState(IStructuredHost host, IHostClient source, long generation, CancellationTokenSource owner)
    {
        watch = owner;
        var ct = owner.Token;
        Action? notify = null; // Told only after this watch leaves its slot, so a restart it asks for is not refused.
        try
        {
            var key = Active?.Log;
            var target = key != null && runTargets.TryGetValue(key, out var known) ? known : null;
            notify = await WatchDisplays(host, source, generation, target, ct);
            if (key != Active?.Log) notify ??= RestartWatch;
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

    internal Task<Action?> WatchDisplays(IStructuredHost host, IHostClient source, long generation, RunLines? target, CancellationToken ct)
    {
        List<LogReader> readers = Active is { } tray ? [tray] : [];
        foreach (var (log, display) in home)
        {
            if (log == target) readers.Add(display);
            else _ = LogReader.WatchLog(host, source, generation, log, [display], ct, followActivity: false);
        }

        return LogReader.WatchLog(host, source, Math.Max(generation, session.Consumed), target, [.. readers], ct,
            wake => session.TakeWake(host, wake, generation, ct), session.RecoverActivity, followActivity: true);
    }
}
