using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>
/// The offline fixture host returns neutral sample data, applies changes in memory and
/// raises the same signals a real adapter will, so the Desktop runs end to end with no host, engine, CLI,
/// Dropbox or network. Its jobs live in small services; this type is the IHostClient seam and the demo hooks.
/// </summary>
public sealed class FakeHostClient : IHostClient, IStructuredHost
{
    private readonly FakeHostState _state = new();
    private readonly FakeHostSignals _signals = new();
    private readonly FakeStatusReader _status;
    private readonly FakeRunService _runs;
    private readonly FakeHostStarter _starter;

    /// <summary>The offline command port sharing this fixture's availability and pause state.</summary>
    public ReleasedCommandHost Commands { get; }

    public string? UnavailableReason => Commands.UnavailableReason;
    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default, Action<string>? progress=null) => Commands.Call(method,input,ct,progress);
    public IReadOnlyCollection<PairInfo> Pairs => Commands.Pairs;
    public event Action? Changed { add => Commands.Changed+=value; remove => Commands.Changed-=value; }

    /// <summary>Creates the fake with the neutral sample data and one offline acceptance scenario.</summary>
    /// <param name="scenario">The offline acceptance case the running Desktop should show.</param>
    /// <param name="simulateLive">
    /// When true, Sync Now runs emit a few live lines on a sample clock; false keeps every call deterministic
    /// for tests.
    /// </param>
    public FakeHostClient(FakeHostScenario scenario = FakeHostScenario.Default, bool simulateLive = false,
        Func<Task>? liveDelay = null)
    {
        _state.SimulateLive = simulateLive;
        _state.LoadSample(FakeHostSamples.Create());
        _runs = new FakeRunService(_state, _signals, liveDelay);
        Commands = ReleasedCommandHost.Sample(_state);
        _status=new(_state,Commands);
        _starter = new FakeHostStarter(_state, Commands);
        ApplyScenario(scenario);
    }

    /// <inheritdoc />
    /// <summary>Forwards the fixture's signal that host state should be read again.</summary>
    public event EventHandler? HostChanged
    {
        add => _signals.HostChanged += value;
        remove => _signals.HostChanged -= value;
    }

    /// <inheritdoc />
    /// <summary>Forwards fixture log lines with their originating run identity.</summary>
    public event EventHandler<LiveLinesEventArgs>? LiveLinesReceived
    {
        add => _signals.LiveLines += value;
        remove => _signals.LiveLines -= value;
    }

    /// <summary>Test and demo hook: sets the reachability the next reads and changes report.</summary>
    public void SetReachability(HostReachability reachability, string? startupNotice = null,
        bool startupRefused = false)
    {
        lock (_state.Gate)
        {
            _state.Reachability = reachability;
            _state.StartupNotice = startupNotice;
            _state.StartupRefused = startupRefused;
        }
    }

    /// <summary>Test hook: sets the compatibility answer the next status read reports.</summary>
    public void SetCompatibility(HostCompatibility compatibility, string? message)
    {
        lock (_state.Gate)
        {
            _state.Compatibility = compatibility;
            _state.CompatibilityMessage = message;
        }
    }

    /// <summary>Test hook: makes the next <see cref="StartHostAsync"/> return this result once.</summary>
    public void SetStartResult(HostStartResult result)
    {
        lock (_state.Gate)
        {
            _state.ScriptedStart = result;
        }
    }

    /// <summary>Test hook: marks one run's lines as no longer kept by the host.</summary>
    public void MarkRunLinesUnavailable(string runId)
    {
        lock (_state.Gate)
        {
            if (_state.Runs.TryGetValue(runId, out var run))
            {
                run.LinesAvailable = false;
            }
        }
    }

    /// <summary>Test hook: makes one run's line read a refusal rather than a pruned log.</summary>
    public void MarkRunLinesRefused(string runId, string reason)
    {
        lock (_state.Gate)
        {
            if (_state.Runs.TryGetValue(runId, out var run))
            {
                run.LinesRefusalText = reason;
            }
        }
    }

    /// <summary>Test hook: makes the host forget one run, so a Sync Now completion cannot be verified.</summary>
    public void RemoveRun(string runId)
    {
        lock (_state.Gate)
        {
            if (_state.Runs.Remove(runId))
            {
                foreach (var pair in _state.Pairs)
                {
                    pair.RunIds.Remove(runId);
                }
            }
        }
    }

    /// <summary>Test and demo hook: appends one live line to a run and raises the live-lines signal.</summary>
    public RunLine EmitLiveLine(string runId, string text, bool isPerFile = false)
    {
        return _runs.EmitLiveLine(runId, text, isPerFile);
    }

    /// <summary>Test hook: emits a live line with an explicit sequence for duplicate and out-of-order delivery checks.</summary>
    public RunLine EmitLiveLineWithSequence(string runId, long sequence, string text,
        bool isPerFile = false)
    {
        return _runs.EmitLiveLine(runId, text, isPerFile, sequence);
    }

    /// <inheritdoc />
    /// <summary>Returns the fixture's current reachability and pair status.</summary>
    public Task<StatusRead> GetStatusAsync(CancellationToken cancellationToken)
    {
        return _status.GetStatusAsync(cancellationToken);
    }

    /// <inheritdoc />
    /// <summary>Lists the selected pair's retained fixture runs.</summary>
    public Task<ApiResult> GetRecentRunsAsync(string pairId, CancellationToken cancellationToken)
    {
        return _runs.ListLogsAsync(new(pairId), cancellationToken, autoSyncOnly: true);
    }

    public Task<ApiResult> ListLogsAsync(RunList request, CancellationToken ct) => _runs.ListLogsAsync(request, ct);
    public RunLines? HistoryTarget(string runId) => _runs.HistoryTarget(runId);
    public Task<ApiResult> ReadPageAsync(RunLines target, CancellationToken ct) => _runs.ReadPageAsync(target, ct);
    public Task<ApiResult> RepairAsync(RepairPair pair, Action<RunLine> progress, CancellationToken ct) => Commands.RepairAsync(pair, progress, ct);

    /// <inheritdoc />
    /// <summary>Reads the full retained fixture log in the selected detail.</summary>
    public Task<ApiResult> GetRunLinesAsync(string runId, RunLineDetail detail, CancellationToken cancellationToken, Func<LinePage,Task<bool>>? more=null) =>
        _runs.ReadPageAsync(HistoryTarget(runId), cancellationToken);

    /// <inheritdoc />
    /// <summary>Simulates an explicit host start and reports its actual outcome.</summary>
    public Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken)
    {
        return _starter.StartHostAsync(cancellationToken);
    }

    private void ApplyScenario(FakeHostScenario scenario)
    {
        switch (scenario)
        {
            case FakeHostScenario.HostNotRunning:
                _state.Reachability = HostReachability.NotRunning;
                break;
            case FakeHostScenario.HostNoAnswer:
                _state.Reachability = HostReachability.NoAnswer;
                break;
            case FakeHostScenario.HostNotTrusted:
                _state.Reachability = HostReachability.NotTrusted;
                break;
            case FakeHostScenario.Incompatible:
                _state.Compatibility = HostCompatibility.Incompatible;
                _state.CompatibilityMessage = FakeHostText.CompatibilityMismatch;
                break;
            case FakeHostScenario.StartupRefused:
                _state.StartupNotice = FakeHostText.StartupRefused;
                _state.StartupRefused = true;
                break;
            case FakeHostScenario.LiveAutoSyncAndRepair:
                StartLiveAutoSyncAndRepair();
                break;
        }
    }

    private void StartLiveAutoSyncAndRepair()
    {
        var pair = _state.FindPair("pair-design");
        if (pair is null)
        {
            return;
        }

        var autoSync = new FakeRunState("run-design-live-autosync", pair.PairId, RunKind.AutoSync,
            DateTimeOffset.UtcNow);
        autoSync.Append(FakeHostSamples.Listing(LogLine.InProgressOutcome));
        var repair = new FakeRunState("run-design-live-repair", pair.PairId, RunKind.RepairRequested,
            DateTimeOffset.UtcNow.AddSeconds(1));
        repair.Append(FakeHostSamples.RepairStart);
        _state.Runs[autoSync.RunId] = autoSync;
        _state.Runs[repair.RunId] = repair;
        pair.RunIds.Add(autoSync.RunId);
        pair.RunIds.Add(repair.RunId);
        pair.State = SyncState.Working;
        if (_state.SimulateLive)
        {
            _runs.ScheduleLiveAutoSync(autoSync, repair);
        }
    }
}
