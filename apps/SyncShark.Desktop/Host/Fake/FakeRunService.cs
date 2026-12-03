using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Reads fixture history and publishes the current AutoSync fixture’s live lines.</summary>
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

    internal Task<RecentRunsResult> GetRecentRunsAsync(string pairId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.TryGetUnavailable(out var outcome, out var text))
            {
                return Task.FromResult(new RecentRunsResult(outcome, [], text));
            }

            var pair = _state.FindPair(pairId);
            if (pair is null)
            {
                return Task.FromResult(new RecentRunsResult(ChangeOutcome.Refused, [],
                    FakeHostText.PairMissing));
            }

            var runs = pair.RunIds.Select(id => _state.Runs.GetValueOrDefault(id)).OfType<FakeRunState>().ToArray();
            var candidates = new[] {
                runs.Where(run => run.IsLive).MaxBy(run => run.StartedAt),
                runs.Where(run => run.Kind == RunKind.AutoSync).MaxBy(run => run.StartedAt),
                runs.Where(run => !run.IsLive && run.Kind != RunKind.AutoSync).MaxBy(run => run.EndedAt ?? run.StartedAt),
            };
            return Task.FromResult(new RecentRunsResult(ChangeOutcome.Done,
                candidates.OfType<FakeRunState>().DistinctBy(run => run.RunId).Select(run => run.ToSummary()).ToArray(), null));
        }
    }

    internal Task<RunLinesResult> GetRunLinesAsync(string runId, RunLineDetail detail,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            if (_state.TryGetUnavailable(out var outcome, out var text))
            {
                return Task.FromResult(new RunLinesResult(RunLinesStatus.Refused, [], outcome, text));
            }

            if (!_state.Runs.TryGetValue(runId, out var run))
            {
                return Task.FromResult(new RunLinesResult(RunLinesStatus.Unavailable, [],
                    ChangeOutcome.Done, null));
            }

            if (run.LinesRefusalText is { } refusal)
            {
                return Task.FromResult(new RunLinesResult(RunLinesStatus.Refused, [],
                    ChangeOutcome.Refused, refusal));
            }

            if (!run.LinesAvailable)
            {
                return Task.FromResult(new RunLinesResult(RunLinesStatus.Unavailable, [],
                    ChangeOutcome.Done, null));
            }

            var lines = run.Lines.Where(line => detail != RunLineDetail.Simple || !line.IsPerFile).ToArray();
            return Task.FromResult(new RunLinesResult(RunLinesStatus.Available, lines,
                ChangeOutcome.Done, null));
        }
    }

    internal RunLine EmitLiveLine(string runId, string text, bool isPerFile = false, long? sequence = null)
    {
        RunLine line;
        lock (_state.Gate)
        {
            if (!_state.Runs.TryGetValue(runId, out var run))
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
