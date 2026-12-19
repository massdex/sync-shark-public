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

    internal Task<ApiResult> ReadActivity(ActivityRequest request, IReadOnlyList<PairInfo> pairs,
        Func<object?,Task> progress, CancellationToken ct)
    {
        async IAsyncEnumerable<(string,RunInfo)> Logs(RunList list, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            var reply = await ListLogsAsync(list, token);
            foreach (var row in (ApiExchange.Optional<Page<RunInfo>>(reply) ?? throw new IOException(reply.Status)).Items) yield return (row.Log, row);
        }
        int capacity=global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;
        if(request.Action==ActivityRead.Progress) lock(_state.Gate)
            return Task.FromResult(ActivityReader.ReadProgress(request,pairs.Where(p=>p.CurrentLog!=null && _state.Runs.ContainsKey(p.CurrentLog))
                .Select(p=>(p.Definition,p.CurrentLog!,_state.Runs[p.CurrentLog!].Activity.Files)),capacity,
                global::SyncShark.Core.Contracts.DeviceWords.Device,global::SyncShark.Core.Contracts.DeviceWords.Bin,ct));
        return ActivityReader.ReadPage(request, pairs, Logs, ReadPageAsync,capacity,
            global::SyncShark.Core.Contracts.DeviceWords.Device, global::SyncShark.Core.Contracts.DeviceWords.Bin, progress, ct);
    }

    // Capture only the requested slice under the fixture lock. Progress can call back into the host.
    internal async Task<ApiResult> ReadPageAsync(RunLines? target, CancellationToken ct, Func<DateTime,Task>? previous = null)
    {
        ct.ThrowIfCancellationRequested();
        var settings = target?.Older != null ? global::SyncShark.Core.Contracts.SettingsParser.Load() : null;
        DateTimeOffset? prior = null;
        var items = new List<LogLineInfo>();
        LinePage page;
        lock (_state.Gate)
        {
            if (_state.NotServing() is { } refused) return refused;
            if (target == null) return new(ApiResult.Missing);
            if (!_state.Pairs.ContainsKey(target.Pair)) return PairAbsent();
            if (!_state.Runs.TryGetValue(target.Log, out var run) || target.Pair != run.PairId || !run.LinesAvailable)
                return new(ApiResult.Missing);
            if (run.LinesRefusalText is { } refusal) return new(ApiResult.Refused, Reason: refusal);
            bool older = target.Older != null;
            var end = target.End ?? run.Position;
            if (end > run.Position) return new(ApiResult.Faults.Unreadable);
            if (target.After < 0 || end < target.After || target.Until < target.Since ||
                older && (target.After != 0 || target.Older!.Before < 0 || target.Older.Before > end)) return new(ApiResult.Faults.Invalid);
            long from = older ? target.Older!.Before ?? end : target.After, position = from;
            int low = 0, high = run.Lines.Count;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (run.Lines[mid].RecordEnd <= from) low = mid + 1;
                else high = mid;
            }
            if (from != 0 && (low == 0 || run.Lines[low - 1].RecordEnd != from)) return new(ApiResult.Faults.Invalid);
            for (int i = older ? low - 1 : low; i >= 0 && i < run.Lines.Count; i += older ? -1 : 1)
            {
                ct.ThrowIfCancellationRequested();
                var line = run.Lines[i];
                if (line.RecordEnd > end) break;
                var at = line.At!.Value;
                var scoped = target.Scope?.Matches(line.Event.Path) ?? true;
                if (scoped && at < target.Since && (prior == null || at > prior)) prior = at;
                var marker = older || target.RunWindow || previous != null ? RunHistory.Read(line.Event) : null;
                bool open = run.IsLive && marker?.Outcome == RunHistory.Running && marker.Start == run.StartedAt;
                bool inWindow = older && marker != null || (marker?.InWindow(at, target.Since, target.Until, open)
                    ?? !(at < target.Since || at >= target.Until));
                if (inWindow && (target.ShowFiles || !line.IsPerFile) && (scoped || previous != null && marker != null))
                    items.Add(new(at, line.Event, line.RecordEnd, open, line.RecordStart));
                position = (older ? line.RecordStart : line.RecordEnd)!.Value;
                if (items.Count == settings?.StoragePageSize) break;
            }
            bool more = position < end && position > from;
            page = older ? new(items, end, null, prior, end, new(position > 0 ? position : null))
                : new(items, position, more ? position : null, prior, more ? end : null);
        }
        if (previous != null && prior is { } day) await previous(day.LocalDateTime.Date);
        return new(ApiResult.Ok, page);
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
