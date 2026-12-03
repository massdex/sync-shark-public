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

    internal Task<ApiResult> GetRecentRunsAsync(string pairId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.TryGetUnavailable(out var outcome, out var text))
            {
                return Task.FromResult(new ApiResult(outcome==ChangeOutcome.HostNotRunning?ApiResult.NotRunning:ApiResult.Unavailable,Reason:text));
            }

            var pair = _state.FindPair(pairId);
            if (pair is null)
            {
                return Task.FromResult(new ApiResult(ApiResult.Refused,Reason:
                    FakeHostText.PairMissing));
            }

            var runs = pair.RunIds.Select(id => _state.Runs.GetValueOrDefault(id)).OfType<FakeRunState>().ToArray();
            return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>(runs.Where(run=>run.Kind==RunKind.AutoSync).OrderByDescending(run=>run.StartedAt).Select(run=>new RunInfo(run.RunId,run.StartedAt.UtcDateTime,run.IsLive)).ToArray(),null)));
        }
    }

    internal Task<ApiResult> GetRunLinesAsync(string runId, RunLineDetail detail,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.TryGetUnavailable(out var outcome, out var text))
            {
                return Task.FromResult(new ApiResult(outcome==ChangeOutcome.HostNotRunning?ApiResult.NotRunning:ApiResult.Unavailable,Reason:text));
            }

            if (!_state.Runs.TryGetValue(runId.EndsWith(":0",StringComparison.Ordinal)?runId[..^2]:runId, out var run))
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

            var lines=run.Lines.Select(line=>new LogLineInfo(run.StartedAt,new(line.IsPerFile?global::SyncShark.Cli.Shared.RunEventKind.Effect:global::SyncShark.Cli.Shared.RunEventKind.Stage,line.Text,"","",""))).ToArray();
            return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(lines,lines.Length,null)));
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

            line = run.Append(text, isPerFile, sequence);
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
        var steps = new[]
        {
            (FakeHostText.Compared64, false),
            (FakeHostText.UploadedAutoSyncNote, true),
        };
        foreach (var (text, isPerFile) in steps)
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

                line = run.Append(text, isPerFile);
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

            finalLine = FinishLocked(run, pair, FakeHostText.AutoSyncFinished);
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
            finalLine = FinishLocked(repair, pair, FakeHostText.RepairCompleted);
        }
        _signals.RaiseLive(repair.RunId, new[] { finalLine });
        _signals.RaiseChanged();
    }

    private RunLine FinishLocked(FakeRunState run, FakePairState pair, string message)
    {
        var final = run.Append(message);
        run.End(RunOutcome.Completed, DateTimeOffset.UtcNow);
        if (!pair.RunIds.Any(runId =>
                _state.Runs.TryGetValue(runId, out var other) && other.IsLive))
        {
            pair.State = SyncState.Watching;
        }

        return final;
    }

}
