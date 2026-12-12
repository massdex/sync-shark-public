using SyncShark.Cli.Shared;
using Op = SyncShark.Core.Contracts.Op;
using Side = SyncShark.Core.Contracts.Side;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Reads fixture history and publishes the current AutoSync fixture's live lines.</summary>
internal sealed class FakeRunService
{
    private readonly FakeHostState _state;
    private readonly FakeHostSignals _signals;
    private readonly Func<Task> _liveDelay;

    internal FakeRunService(FakeHostState state, FakeHostSignals signals, Func<Task>? liveDelay = null)
    {
        _state = state;
        _signals = signals;
        // Tests inject their pacing; otherwise each scripted line only yields, so it arrives after the caller subscribes.
        _liveDelay = liveDelay ?? (async () => await Task.Yield());
    }

    internal Task<ApiResult> ListLogsAsync(RunList request, CancellationToken cancellationToken, bool autoSyncOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.NotServing() is { } refused)
            {
                return Task.FromResult(refused);
            }

            if (!_state.Pairs.ContainsKey(request.Pair))
            {
                return Task.FromResult(PairAbsent());
            }

            var runs = _state.Runs.Values.Where(run => run.PairId == request.Pair);
            return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>(runs.Where(run=>request.After == null && (!autoSyncOnly || run.IsAutoSync)).OrderByDescending(run=>run.StartedAt).Select(run=>new RunInfo(run.RunId,run.StartedAt.UtcDateTime,run.IsLive)).ToArray(),null)));
        }
    }

    internal RunLines? HistoryTarget(string runId)
    {
        lock (_state.Gate)
        {
            var log = runId.EndsWith(":0", StringComparison.Ordinal) ? runId[..^2] : runId;
            return _state.Runs.TryGetValue(log, out var run) ? new(run.PairId, log) : null;
        }
    }

    // One locked read of a fake run's recorded lines as one page, forward or backward, filtered by time window only (no Scope or ShowFiles filter, End clamped); a split would pass the locked run state between helpers.
    internal Task<ApiResult> ReadPageAsync(RunLines? target,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.NotServing() is { } refused)
            {
                return Task.FromResult(refused);
            }

            if (target != null && !_state.Pairs.ContainsKey(target.Pair))
            {
                return Task.FromResult(PairAbsent());
            }

            if (target == null || !_state.Runs.TryGetValue(target.Log, out var run) || target.Pair != run.PairId)
            {
                return Task.FromResult(new ApiResult(ApiResult.Missing));
            }

            if (run.LinesRefusalText is { } refusal)
            {
                return Task.FromResult(new ApiResult(ApiResult.Refused,Reason:refusal));
            }

            if (!run.LinesAvailable)
            {
                return Task.FromResult(new ApiResult(ApiResult.Missing));
            }

            var end = Math.Min(target.End ?? long.MaxValue, run.Lines.Count());
            if (target.After < 0 || target.After > end) return Task.FromResult(new ApiResult(ApiResult.Invalid));
            long before=target.Older?.Before??end;
            if(before<0 || before>end) return Task.FromResult(new ApiResult(ApiResult.Invalid));
            var start=target.Older==null ? target.After : Math.Max(0,before-global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize);
            var slice=run.Lines.Skip((int)start).Take((int)(before-start));
            if(target.Older!=null) slice=slice.Reverse();
            var lines = slice
                .Select(line => new LogLineInfo(line.At!.Value, line.Event,line.RecordEnd,run.IsLive && RunHistory.Read(line.Event)?.Outcome==RunHistory.Running,line.RecordStart)).ToArray();
            return Task.FromResult(new ApiResult(ApiResult.Ok, new LinePage(lines.Where(l=>target.RunWindow && RunHistory.Read(l.Event) is {} marker ? marker.InWindow(l.At,target.Since,target.Until,run.IsLive && marker.Outcome==RunHistory.Running) : !(l.At<target.Since || l.At>=target.Until)).ToArray(), end, null,lines.Where(l=>l.At<target.Since).Max(l=>(DateTimeOffset?)l.At),target.Older!=null ? end : null,target.Older==null ? null : new(start==0 ? null : start))));
        }
    }

    // As the live host: both history reads name a configured pair, and an unknown pair is absent.
    private static ApiResult PairAbsent() => new(ApiResult.Absent, Reason: FakeHostText.PairMissing);

    internal RunLine EmitLiveLine(string runId, string text, bool isPerFile = false, long? sequence = null)
    {
        RunLine line;
        lock (_state.Gate)
        {
            if (!_state.Runs.TryGetValue(runId.EndsWith(":0",StringComparison.Ordinal)?runId[..^2]:runId, out var run))
            {
                throw new InvalidOperationException(FakeHostText.NoRun(runId));
            }

            line = run.Append(new RunLine(0, text, isPerFile).Event, sequence);
        }

        _signals.RaiseLive(runId, new[] { line });
        _signals.RaiseChanged();
        return line;
    }

    internal void ScheduleLiveAutoSync(FakeRunState run, FakeRunState repair)
    {
        _ = EmitLiveAutoSyncAsync(run, repair);
    }

    private async Task EmitLiveAutoSyncAsync(FakeRunState run, FakeRunState repair)
    {
        var steps = new[] { FakeHostSamples.Listing(LogLine.InProgressOutcome), FakeHostSamples.Effect(Op.Upload, FakeStrings.Get("SampleLiveUpload"), Side.Remote) };
        foreach (var item in steps)
        {
            await _liveDelay().ConfigureAwait(false);
            RunLine? line = null;

            lock (_state.Gate)
            {
                if (!run.IsLive)
                {
                    return;
                }

                if (!_state.Pairs.ContainsKey(run.PairId))
                {
                    return;
                }

                line = run.Append(item);
            }

            if (line is not null)
            {
                _signals.RaiseLive(run.RunId, new[] { line });
                _signals.RaiseChanged();
            }
        }

        RunLine? finalLine = null;
        lock (_state.Gate)
        {
            if (!run.IsLive)
            {
                return;
            }

            if (!_state.Pairs.ContainsKey(run.PairId))
            {
                return;
            }

            finalLine = FinishLocked(run, FakeHostSamples.Listing(LogLine.EndedOutcome));
        }

        if (finalLine is not null)
        {
            _signals.RaiseLive(run.RunId, new[] { finalLine });
        }

        _signals.RaiseChanged();
        await _liveDelay().ConfigureAwait(false);
        lock (_state.Gate)
        {
            if (!repair.IsLive || !_state.Pairs.ContainsKey(repair.PairId)) return;
            finalLine = FinishLocked(repair, FakeHostSamples.RepairEnd);
        }
        _signals.RaiseLive(repair.RunId, new[] { finalLine });
        _signals.RaiseChanged();
    }

    private static RunLine FinishLocked(FakeRunState run, RunEvent message)
    {
        run.Append(message);
        return run.End(RunHistory.Completed, DateTimeOffset.UtcNow);
    }

}
