using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>The one owner of the host pipe session: discovery, reconnect, checked sends and the pairs the host last reported.</summary>
internal sealed class LiveHost : IHostClient, IStructuredHost, IDisposable
{
    private readonly EngineSettings settings;
    private readonly Func<string, EngineSettings, CancellationToken, Task>? writeDiagnostic;
    private readonly CancellationTokenSource lifetime = new();
    private readonly string setupClaim;
    private readonly string pipeName;
    private Task? reconnectWait;
    private int? reconnectAttempt;
    private HostInfo? info;
    private volatile HostInfo? fullInfo;

    internal LiveHost(string? setupClaimPath = null, string? hostPipe = null,
        Func<string, EngineSettings, CancellationToken, Task>? writeDiagnostic = null, EngineSettings? loaded = null, bool startedWithHost = false)
    {
        settings = loaded ?? SettingsParser.Load();
        this.writeDiagnostic = writeDiagnostic;
        setupClaim = setupClaimPath ?? ResourceNames.SetupLockPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        pipeName = hostPipe ?? PipeName.Name;
        // Windows starts the host beside this app and may be later with it: the first look then counts like one after a lost session.
        if (startedWithHost) reconnectAttempt = 0;
        Logs = new(this);
    }

    private int timeout => settings.HostPipeConnectTimeoutMilliseconds;
    /// <summary>The log watch of this session.</summary>
    internal LogWatch Logs { get; }
    /// <summary>The newest host change these pairs already hold.</summary>
    internal long Consumed { get; private set; }
    /// <summary>The connected host while a watch may run on it: ready, and its full status read.</summary>
    internal HostInfo? Watchable => info?.State == HostInfo.Ready && ReferenceEquals(info, fullInfo) && !lifetime.IsCancellationRequested ? info : null;
    /// <summary>Cancelled when the session ends.</summary>
    internal CancellationToken Lifetime => lifetime.Token;
    /// <summary>The instance whose full status this client holds; null while it has none.</summary>
    internal string? Instance => fullInfo?.Instance;
    /// <summary>Whether actions leave a diagnostic line.</summary>
    internal bool HasDiagnostics => writeDiagnostic != null;
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; } = [];
    public string? UnavailableReason => fullInfo?.State == HostInfo.Ready ? null : info?.Reason ?? ApiResult.Unavailable;

    public event EventHandler? HostChanged;
    public event Action? Changed;
    internal event Action<IReadOnlyList<PairInfo>, string?, CancellationToken>? ActivityChanged;
    public event EventHandler<LiveLinesEventArgs>? LiveLinesReceived { add { } remove { } }

    public void Dispose() => lifetime.Cancel();

    public Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) => Send(method, input, ct, null);

    public Task<ApiResult> StreamAsync<T>(string method, T input, Func<JsonElement, Task> output, CancellationToken ct) => Send(method, input, ct, output);

    private Task<ApiResult> Send<T>(string method, T input, CancellationToken ct, Func<JsonElement, Task>? output) =>
        WithPeer(method, ct, (pipe, instance, token) => ApiExchange.Send(pipe, method, input, instance, token, output), input: input);

    /// <summary>Use the instance that supplied the selection, including across previews and page boundaries.</summary>
    public Func<string, object, CancellationToken, Task<ApiResult>> BindNoticeAction() =>
        new NoticeSender(this, fullInfo?.State == HostInfo.Ready ? Instance : null).Send;

    internal async Task WriteDiagnostic(string text, CancellationToken ct)
    {
        // Opening the file and checking disk space are synchronous even with an asynchronous stream.
        try { await Task.Run(() => writeDiagnostic!(text, settings, ct), ct); }
        catch (Exception failure) when (LocalErrors.IsManagedIoFailure(failure)) { Trace.TraceWarning(failure.ToString()); }
    }

    /// <summary>Refuses a request without sending it; a refused action is logged, a read or preview is not.</summary>
    internal static ApiResult Refuse(string method, object? input, string status)
    {
        if (ApiWire.IsAction(HostMethods.Changing.Contains(method), input)) LogFiles.Result(method, status);
        return new(status);
    }

    // One function: one exchange owns its pipe, and only its own reply can tell whether the session it started on is lost.
    internal async Task<ApiResult> WithPeer(string method, CancellationToken ct, Func<Stream, string?, CancellationToken, Task<ApiResult>> exchange,
        string? original = null, object? input = null)
    {
        bool discovery = method == HostMethods.HostGet, listing = method == HostMethods.PairList;
        var current = listing ? info : fullInfo;
        var action = ApiWire.IsAction(HostMethods.Changing.Contains(method), input);
        if (!discovery && current?.State != HostInfo.Ready) return Refuse(method, input, ApiResult.Unavailable);
        if (!discovery && current?.Methods.Contains(method) != true) return Refuse(method, input, ApiResult.Unsupported);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        NamedPipeClientStream? pipe = null;
        ApiResult? reply = null;
        try
        {
            (bool Absent, Process? Peer) connected;
            while (true)
            {
                cancel.Token.ThrowIfCancellationRequested();
                pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    connected = await PeerIdentity.ConnectAsync(pipe, pipeName, timeout, cancel.Token);
                    break;
                }
                catch (TimeoutException)
                {
                    // Connect already waited for the busy pipe; reopen immediately unless the session ended.
                    pipe.Dispose();
                    if (SetupClaim.IsHeld(setupClaim)) return reply = Refuse(method, input, ApiResult.Unavailable);
                    if (!discovery && (listing ? info : fullInfo)?.Instance != current?.Instance) return Refuse(method, input, ApiResult.Stale);
                }
            }

            using var peer = connected.Peer;
            if (connected.Absent) return reply = Refuse(method, input, ApiResult.NotRunning);
            if (peer == null) return reply = Refuse(method, input, ApiResult.NotTrusted);
            return reply = await exchange(pipe, discovery ? null : current?.Instance, cancel.Token);
        }
        finally
        {
            var lostReply = reply?.Status == ApiResult.Unknown && pipe?.IsConnected == false;
            if (action && lostReply) LogFiles.Result(method, LogFiles.Unconfirmed);
            pipe?.Dispose();
            // Only a bound action treats Stale as a lost session; Files also uses it for a reset cursor.
            if (!discovery && !listing && method != HostMethods.HostWatch && !cancel.IsCancellationRequested &&
                fullInfo?.Instance == current?.Instance && (lostReply || reply?.Status is ApiResult.NotRunning or ApiResult.NotTrusted or ApiResult.Unavailable
                    || reply?.Status == ApiResult.Stale && original == current?.Instance))
            {
                RecoverActivity();
            }
        }
    }

    /// <summary>Forgets the lost session and asks for a new status read.</summary>
    internal void RecoverActivity()
    {
        fullInfo = null;
        HostChanged?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<List<PairInfo>> PairPages(IStructuredHost source, Func<string?, PageFrom> request, CancellationToken ct)
    {
        List<PairInfo> items = [];
        string? after = null;
        do
        {
            var page = ApiExchange.Required<Page<PairInfo>>(await source.Call(HostMethods.PairList, request(after), ct));
            items.AddRange(page.Items);
            after = page.Next;
        }
        while (after != null);
        return items;
    }

    public async Task<StatusRead> GetStatusAsync(CancellationToken ct)
    {
        try
        {
            var answer = SetupClaim.IsHeld(setupClaim) ? StatusRead.Installing.Reply : await Call(HostMethods.HostGet, new Empty(), ct);
            if (answer.Status == ApiResult.Unavailable)
            {
                Reconnect(installing: true);
                return StatusRead.Installing;
            }

            var reconnecting = info != null || reconnectAttempt.HasValue;
            var host = answer.IsOk() ? ApiExchange.Required<HostInfo>(answer) : null;
            info = host?.Version == ApiWire.Version ? host : null;
            if (info?.Instance != fullInfo?.Instance) fullInfo = null;
            if (answer.Status == ApiResult.Unknown || reconnecting && answer.Status == ApiResult.NotRunning ||
                info?.State is HostInfo.Starting or HostInfo.Stopping)
            {
                Reconnect();
                return new(answer, host, []);
            }

            var rows = ReadPairs(info?.State == HostInfo.Ready ? await PairPages(this, after => new(after), ct) : null);
            reconnectAttempt = null;
            Logs.RestartWatch();
            return new(answer, host, rows);
        }
        catch when (!ct.IsCancellationRequested && !lifetime.IsCancellationRequested)
        {
            Reconnect();
            throw;
        }
    }

    private void Reconnect(bool installing = false)
    {
        info = null;
        ReadPairs(null);
        reconnectAttempt ??= 0;
        if (reconnectWait is { IsCompleted: false }) return;
        var delay = settings.Backoff.RetryDelay(reconnectAttempt.Value);
        if (!installing) reconnectAttempt++;
        reconnectWait = RefreshAfterDelay(delay, lifetime.Token);
    }

    private async Task RefreshAfterDelay(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            // Windows tells nobody that setup let go of its claim, so this looks again in the rhythm of every other reconnect.
            do await Task.Delay(delay, ct);
            while (SetupClaim.IsHeld(setupClaim));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The status read reports the error. */ }
        reconnectWait = null;
        if (reconnectAttempt.HasValue) HostChanged?.Invoke(this, EventArgs.Empty);
    }

    internal IReadOnlyList<PairInfo> ReadPairs(IReadOnlyList<PairInfo>? page)
    {
        Logs.StopWatch();
        Consumed = info?.Generation ?? 0;
        if (page != null) Pairs = page;
        fullInfo = info;
        return page ?? [];
    }

    /// <summary>
    /// Takes one wake of the watch that started at <paramref name="generation"/>: light changes are merged into the pairs and told at once.
    /// Returns what to tell once the watch has ended because full status is needed; null while it goes on.
    /// </summary>
    internal async Task<Action?> TakeWake(IStructuredHost host, Wake wake, long generation, CancellationToken ct)
    {
        if (PairStatusUpdates.NeedsFullStatus(wake, generation)) return () => Changed?.Invoke();
        Exception? error = null;
        IReadOnlyList<PairInfo> rows = [];
        try
        {
            rows = wake.LivePairs is { } livePairs
                ? PairStatusUpdates.MergeLive(Pairs, livePairs)
                : PairStatusUpdates.MergeLight(Pairs, await PairPages(host, after => new(after, DefinitionOnly: true), ct));
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(info, fullInfo)) return null;
            Pairs = rows;
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or JsonException)
        {
            error = e;
        }

        ct.ThrowIfCancellationRequested();
        Consumed = wake.Generation;
        ActivityChanged?.Invoke(rows, error == null ? null : ClientText.Get(ClientKey.HomeLiveUnavailable), ct);
        if (error != null && HasDiagnostics) await WriteDiagnostic(error.ToString(), ct);
        return null;
    }

    public Task<ApiResult> ListLogsAsync(RunList request, CancellationToken ct) => Call(HostMethods.For<RunList>(), request, ct);

    public Task<ApiResult> ReadLines(RunLines target, CancellationToken ct, Func<LinePage, Task<bool>> more) =>
        WithPeer(HostMethods.For<RunLines>(), ct, (pipe, instance, token) => LogReader.ReadPages(pipe, instance, target, token, more));

    public async Task<HostStartResult> StartHostAsync(CancellationToken ct)
    {
        if (SetupClaim.IsHeld(setupClaim)) return new(HostStartStatus.Updating, null);
        try { return new(await HostLaunch.StartAsync(ct) == CliSyntax.SuccessExitCode ? HostStartStatus.Ready : HostStartStatus.Failed, null); }
        catch (InvalidDataException) { return new(HostStartStatus.Uncertain, null); }
    }
}
