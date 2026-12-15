using SyncShark.Cli.Shared;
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
    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) => Commands.Call(method,input,ct);
    public Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) => Commands.StreamAsync(method,input,output,ct);
    public IReadOnlyCollection<PairInfo> Pairs => Commands.Pairs;
    public event Action? Changed { add => Commands.Changed+=value; remove => Commands.Changed-=value; }

    /// <summary>Creates the fake with the neutral sample data and one offline acceptance scenario.</summary>
    /// <param name="scenario">The offline acceptance case the running Desktop should show.</param>
    /// <param name="simulateLive">
    /// When true, Sync Now runs emit a few live lines in their scripted order; false keeps every call deterministic
    /// for tests.
    /// </param>
    public FakeHostClient(FakeHostScenario scenario = FakeHostScenario.Default, bool simulateLive = false,
        Func<Task>? liveDelay = null)
    {
        _state.SimulateLive = simulateLive;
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
        add
        {
            _signals.LiveLines += value;
            // Like a position watch, a new subscription observes writes made while the screen was away.
            (string Log, long End)[] current;
            lock (_state.Gate) current = _state.Runs.Values.Where(r => r.IsLive).Select(r => (r.RunId, r.Position)).ToArray();
            foreach (var (log, end) in current) value?.Invoke(this, new(log, [], position: end));
        }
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
            _state.Runs.Remove(runId);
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
    /// <summary>The fixture log a run ID names, for reading it through ReadLines.</summary>
    public RunLines? HistoryTarget(string runId) => _runs.HistoryTarget(runId);
    public Task<ApiResult> ReadLines(RunLines target,CancellationToken ct,Func<LinePage,Task<bool>> more) => _runs.ReadPageAsync(target with { ShowFiles = true },ct);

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
        const string pair = "pair-design";
        if (!_state.Pairs.ContainsKey(pair))
        {
            return;
        }

        var autoSync = new FakeRunState("run-design-live-autosync", pair, RunHistory.AutoSync, LogLine.Automatic,
            DateTimeOffset.UtcNow);
        autoSync.Append(FakeHostSamples.Listing(LogLine.InProgressOutcome));
        var repair = new FakeRunState("run-design-live-repair", pair, RunHistory.Repair, LogLine.Requested,
            DateTimeOffset.UtcNow.AddTicks(TimeSpan.TicksPerSecond));
        repair.Append(FakeHostSamples.RepairStart);
        _state.Runs[autoSync.RunId] = autoSync;
        _state.Runs[repair.RunId] = repair;
        if (_state.SimulateLive)
        {
            _runs.ScheduleLiveAutoSync(autoSync, repair);
        }
    }
}
