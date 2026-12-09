using SyncShark.Cli.Shared;
using Op = SyncShark.Core.Contracts.Op;
using Side = SyncShark.Core.Contracts.Side;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Reads fixture history and publishes the current AutoSync fixture's live lines.</summary>
internal sealed class FakeRunService
{
    private const int SampleLiveLineDelayMilliseconds = 400;

    private readonly FakeHostState _state;
    private readonly FakeHostSignals _signals;
    private readonly Func<Task> _liveDelay;

    internal FakeRunService(FakeHostState state, FakeHostSignals signals, Func<Task>? liveDelay = null)
    {
        _state = state;
        _signals = signals;
        _liveDelay = liveDelay ?? (() => Task.Delay(SampleLiveLineDelayMilliseconds));
    }

    internal Task<ApiResult> ListLogsAsync(RunList request, CancellationToken cancellationToken, bool autoSyncOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.TryGetUnavailable(out var outcome, out var text))
            {
                return Task.FromResult(new ApiResult(outcome==ChangeOutcome.HostNotRunning?ApiResult.NotRunning:ApiResult.Unavailable,Reason:text));
            }

            var pair = _state.FindPair(request.Pair);
            if (pair is null)
            {
                return Task.FromResult(new ApiResult(ApiResult.Refused,Reason:
                    FakeHostText.PairMissing));
            }

            var runs = pair.RunIds.Select(id => _state.Runs.GetValueOrDefault(id)).OfType<FakeRunState>().ToArray();
            return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>(runs.Where(run=>request.After == null && (!autoSyncOnly || run.Kind == RunKind.AutoSync)).OrderByDescending(run=>run.StartedAt).Select(run=>new RunInfo(run.RunId,run.StartedAt.UtcDateTime,run.IsLive)).ToArray(),null)));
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

    internal Task<ApiResult> ReadPageAsync(RunLines? target,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.TryGetUnavailable(out var outcome, out var text))
            {
                return Task.FromResult(new ApiResult(outcome==ChangeOutcome.HostNotRunning?ApiResult.NotRunning:ApiResult.Unavailable,Reason:text));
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
            var lines = run.Lines.Skip((int)target.After).Take((int)(end - target.After))
                .Select(line => new LogLineInfo(line.At!.Value, line.Event)).ToArray();
            return Task.FromResult(new ApiResult(ApiResult.Ok, new LinePage(lines.Where(l=>target.RunWindow && RunHistory.Read(l.Event) is {} marker ? marker.InWindow(l.At,target.Since,target.Until,run.IsLive && marker.Outcome==RunHistory.Running) : !(l.At<target.Since || l.At>=target.Until)).ToArray(), end, null,lines.Where(l=>l.At<target.Since).Max(l=>(DateTimeOffset?)l.At))));
        }
    }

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

                var pair = _state.FindPair(run.PairId);
                if (pair is null)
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

            var pair = _state.FindPair(run.PairId);
            if (pair is null)
            {
                return;
            }

            finalLine = FinishLocked(run, pair, FakeHostSamples.Listing(LogLine.EndedOutcome));
        }

        if (finalLine is not null)
        {
            _signals.RaiseLive(run.RunId, new[] { finalLine });
        }

        _signals.RaiseChanged();
        await _liveDelay().ConfigureAwait(false);
        lock (_state.Gate)
        {
            if (!repair.IsLive || _state.FindPair(repair.PairId) is not {} pair) return;
            finalLine = FinishLocked(repair, pair, FakeHostSamples.RepairEnd);
        }
        _signals.RaiseLive(repair.RunId, new[] { finalLine });
        _signals.RaiseChanged();
    }

    private RunLine FinishLocked(FakeRunState run, FakePairState pair, RunEvent message)
    {
        run.Append(message);
        var final = run.End(RunOutcome.Completed, DateTimeOffset.UtcNow);
        if (!pair.RunIds.Any(runId =>
                _state.Runs.TryGetValue(runId, out var other) && other.IsLive))
        {
            pair.State = SyncState.Watching;
        }

        return final;
    }

}
