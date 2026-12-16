using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

// The one owner of the host pipe session: discovery, reconnect, checked sends, the bound notice sender and log subscriptions.
internal sealed class LiveHost(string? setupClaimPath = null, string? hostPipe = null, Func<string,EngineSettings,CancellationToken,Task>? writeDiagnostic = null) : IHostClient, IStructuredHost, IDisposable
{
    private static readonly HashSet<string> Actions = ChangingMethods();
    private static HashSet<string> ChangingMethods() {
        using var catalog = CliCatalogResource.Load(typeof(ResourceNames).Assembly,ResourceNames.Cli);
        return CliCatalogResource.ChangingMethods(catalog.RootElement);
    }
    private readonly CancellationTokenSource lifetime = new();
    private readonly string setupClaim = setupClaimPath ?? ResourceNames.SetupLockPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private readonly string pipeName = hostPipe ?? PipeName.Name;
    private Task? reconnectWait;
    private int? reconnectAttempt;
    private HostInfo? info;
    private volatile HostInfo? fullInfo;
    private long consumed;
    private CancellationTokenSource? watch;
    internal readonly LogReader Activity=new(), History=new();
    private IReadOnlyList<(RunLines Target,LogReader Reader)> home=[];
    internal void FollowHome(IReadOnlyList<(RunLines Target,LogReader Reader)> readers) {
        if(home.Count==0 && readers.Count==0) return;
        StopWatch(); home=readers; RestartWatch();
    }
    private LogReader? Active => Activity.Deliver!=null && Activity.Log!=null ? Activity : History.Wake!=null ? History : null;
    internal bool FollowingHistory => History.Wake != null && Active?.Log == History.Log;
    internal event Action? FollowChanged;
    private void StopWatch() { watch?.Cancel(); watch=null; }
    internal void Follow(LogReader display, Action<LiveLinesEventArgs>? deliver, Func<Wake,CancellationToken,Task>? wake = null) {
        if (display.Deliver == deliver && display.Wake == wake) return;
        StopWatch();
        display.Deliver = deliver;
        display.Wake = wake;
        RestartWatch();
        FollowChanged?.Invoke();
    }
    private void RestartWatch() { if(info?.State!=HostInfo.Ready || !ReferenceEquals(info,fullInfo) || watch!=null || lifetime.IsCancellationRequested) return; _=WatchState(this,this,info.Generation,CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token)); }

    private readonly EngineSettings settings = SettingsParser.Load();
    private int timeout => settings.HostPipeConnectTimeoutMilliseconds;
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; } = [];
    public string? UnavailableReason => fullInfo?.State==HostInfo.Ready?null:info?.Reason??ApiResult.Unavailable;
    public event EventHandler? HostChanged;
    public event Action? Changed;
    internal event Action<IReadOnlyList<PairInfo>,string?,CancellationToken>? ActivityChanged;
    public event EventHandler<LiveLinesEventArgs>? LiveLinesReceived { add {} remove {} }
    public void Dispose() => lifetime.Cancel();

    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default) => Send(method,input,ct,null);

    public Task<ApiResult> StreamAsync<T>(string method,T input,Func<JsonElement,Task> output,CancellationToken ct)=>Send(method,input,ct,output);
    private Task<ApiResult> Send<T>(string method,T input,CancellationToken ct,Func<JsonElement,Task>? output) =>
        WithPeer(method,ct,(pipe,instance,token)=>ApiExchange.Send(pipe,method,input,instance,token,output),input:input);
    /// <summary>Use the instance that supplied the selection, including across previews and page boundaries.</summary>
    public Func<string,object,CancellationToken,Task<ApiResult>> BindNoticeAction()
    {
        var original = fullInfo is { State: HostInfo.Ready } ready ? ready.Instance : null;
        return async (method,input,ct) => {
            var start = Stopwatch.GetTimestamp();
            ApiResult reply = new(ApiResult.Failed);
            NoticeActionResult? result = null;
            try {
                ct.ThrowIfCancellationRequested();
                if (original == null) { if (Actions.Contains(method)) LogFiles.Result(method,ApiResult.Faults.Unavailable); return reply = new(ApiResult.Unavailable); }
                return reply = await WithPeer(method,ct,async (pipe,instance,token) => {
                    if (instance != original || fullInfo?.Instance != original) { var stale = new ApiResult(ApiResult.Stale); LogFiles.Result(method,stale.Status); return stale; }
                    var terminal = await ApiExchange.Send(pipe,method,input,original,token);
                    if (!terminal.IsOk()) return terminal;
                    try { result = ApiExchange.Optional<NoticeActionResult>(terminal); }
                    catch (JsonException) { return new(ApiResult.Unknown); }
                    return result?.Counts == null ? new(ApiResult.Unknown) : terminal with { Value = result };
                },original,input);
            } catch (OperationCanceledException) { reply = new(ApiResult.Cancelled); throw; }
            finally {
                if (writeDiagnostic != null) {
                    var operation = input is ItemList { View: ItemList.Ignored } ? NoticeOffer.Restore : method;
                    await WriteDiagnostic(NoticePreview.BatchLog(operation,start,reply,result),CancellationToken.None);
                }
            }
        };
    }
    private async Task WriteDiagnostic(string text,CancellationToken ct)
    {
        // Opening the file and checking disk space are synchronous even with an asynchronous stream.
        try { await Task.Run(()=>writeDiagnostic!(text,settings,ct),ct); }
        catch(Exception failure) when(LocalErrors.IsManagedIoFailure(failure)) { Trace.TraceWarning(failure.ToString()); }
    }
    private async Task<ApiResult> WithPeer(string method,CancellationToken ct,Func<Stream,string?,CancellationToken,Task<ApiResult>> exchange,string? original = null,object? input = null)
    {
        bool discovery = method == HostMethods.HostGet, listing = method == HostMethods.PairList;
        var current = listing ? info : fullInfo;
        var action = Actions.Contains(method) && input is not (EmptyBin {Preview:true} or AddPair {Preview:true} or AcceptRoots {Preview:true} or ItemRename {Preview:true} or SetExclusion {Preview:true});
        ApiResult Refuse(string status) { if (action) LogFiles.Result(method,status); return new(status); }
        if (!discovery && current?.State != HostInfo.Ready) return Refuse(ApiResult.Unavailable);
        if (!discovery && current?.Methods.Contains(method) != true) return Refuse(ApiResult.Unsupported);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        NamedPipeClientStream? pipe = null;
        ApiResult? reply = null;
        try {
            (bool Absent, Process? Peer) connected;
            while (true) {
                cancel.Token.ThrowIfCancellationRequested();
                pipe = new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                try { connected = await PeerIdentity.ConnectAsync(pipe,pipeName,timeout,cancel.Token); break; }
                catch (TimeoutException) {
                    // Connect already waited for the busy pipe; reopen immediately unless the session ended.
                    pipe.Dispose();
                    if (SetupClaim.IsHeld(setupClaim)) return reply = Refuse(ApiResult.Unavailable);
                    if (!discovery && (listing ? info : fullInfo)?.Instance != current?.Instance) return Refuse(ApiResult.Stale);
                }
            }
            using var peer = connected.Peer;
            return reply = connected.Absent ? Refuse(ApiResult.NotRunning) : peer == null ? Refuse(ApiResult.NotTrusted)
                : await exchange(pipe,discovery ? null : current?.Instance,cancel.Token);
        } catch (Exception error) { if (action) LogFiles.Result(method,error.GetType().Name); throw; }
        finally {
            var lostReply = reply?.Status == ApiResult.Unknown && pipe?.IsConnected == false;
            if (action && lostReply) LogFiles.Result(method,LogFiles.Unconfirmed);
            pipe?.Dispose();
            // Only a bound action treats Stale as a lost session; Files also uses it for a reset cursor.
            if (!discovery && !listing && method != HostMethods.HostWatch && !cancel.IsCancellationRequested &&
                fullInfo?.Instance == current?.Instance && (lostReply || reply?.Status is ApiResult.NotRunning or ApiResult.NotTrusted or ApiResult.Unavailable
                    || reply?.Status == ApiResult.Stale && original == current?.Instance))
                RecoverActivity();
        }
    }
    private void RecoverActivity() {
        fullInfo = null;
        HostChanged?.Invoke(this,EventArgs.Empty);
    }
    private async Task<List<T>> Pages<T,U>(string method,Func<string?,U> request,CancellationToken ct,IStructuredHost? source=null)
    {
        List<T> items=[]; string? after=null;
        do { var page=ApiExchange.Required<Page<T>>(await (source??this).Call(method,request(after),ct)); items.AddRange(page.Items); after=page.Next; } while(after!=null);
        return items;
    }
    public async Task<StatusRead> GetStatusAsync(CancellationToken ct)
    {
        try {
            var answer = SetupClaim.IsHeld(setupClaim) ? StatusRead.Installing.Reply : await Call(HostMethods.HostGet,new Empty(),ct);
            if (answer.Status == ApiResult.Unavailable) {
                Reconnect(installing:true);
                return StatusRead.Installing;
            }
            var reconnecting = info != null || reconnectAttempt.HasValue;
            var host = answer.IsOk() ? ApiExchange.Required<HostInfo>(answer) : null;
            info = host?.Version == ApiWire.Version ? host : null;
            if (info?.Instance != fullInfo?.Instance) fullInfo = null;
            if (answer.Status == ApiResult.Unknown || reconnecting && answer.Status == ApiResult.NotRunning ||
                info?.State is HostInfo.Starting or HostInfo.Stopping) {
                Reconnect();
                return new(answer,host,[]);
            }
            var rows = ReadPairs(info?.State == HostInfo.Ready ? await Pages<PairInfo,PageFrom>(HostMethods.PairList,a=>new(a),ct) : null);
            reconnectAttempt = null;
            foreach(var p in rows) {
                if (p.CurrentLog is {} log) runTargets[log]=new(p.Definition.Id,log);
                foreach(var span in new[]{p.RunningFull,p.LastEndedFull}.OfType<RepairSpan>()) runTargets[SpanKey(span)]=new(p.Definition.Id,span.Log,span.Start,End:span.End);
            }
            RestartWatch();
            return new(answer,host,rows);
        } catch when (!ct.IsCancellationRequested && !lifetime.IsCancellationRequested) {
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
        var delay = installing ? TimeSpan.FromMilliseconds(timeout) : settings.Backoff.RetryDelay(reconnectAttempt.Value);
        if (!installing) reconnectAttempt++;
        reconnectWait = RefreshAfterDelay(delay,lifetime.Token);
    }
    private async Task RefreshAfterDelay(TimeSpan delay, CancellationToken ct)
    {
        try { await Task.Delay(delay, ct); while (SetupClaim.IsHeld(setupClaim)) await Task.Delay(timeout, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The status read reports the error. */ }
        reconnectWait = null;
        if (reconnectAttempt.HasValue) HostChanged?.Invoke(this, EventArgs.Empty);
    }
    internal IReadOnlyList<PairInfo> ReadPairs(IReadOnlyList<PairInfo>? page) {
        StopWatch(); consumed=info?.Generation ?? 0;
        if(page!=null) Pairs=page;
        fullInfo=info;
        return page ?? [];
    }
    internal static string SpanKey(RepairSpan span)=>span.Log+":"+span.Start;
    internal async Task WatchState(IStructuredHost host,IHostClient source,long generation,CancellationTokenSource owner) {
        watch=owner;
        var ct=owner.Token; Action? notify=null; // Told only after this watch leaves its slot, so a restart it asks for is not refused.
        try {
            var display=Active; var key=display?.Log; var target=key!=null && runTargets.TryGetValue(key,out var t)?t:null;
            notify=await WatchDisplays(host,source,generation,target,ct,fullInfo?.SupportsActivityWatch == true);
            if (key != Active?.Log) notify ??= RestartWatch;
        } finally { if(ReferenceEquals(owner,watch)) watch=null; if(ct.IsCancellationRequested) notify=null; owner.Cancel(); owner.Dispose(); notify?.Invoke(); }
    }
    internal Task<Action?> WatchDisplays(IStructuredHost host,IHostClient source,long generation,RunLines? target,CancellationToken ct,bool supportsActivityWatch=false) {
        var key=Active?.Log;
        var readers=new[]{Activity,History}.Where(d=>(d.Deliver!=null || d.Wake!=null) && d.Log==key).ToList();
        foreach(var (log,display) in home)
            if(log==target) readers.Add(display); else _=LogReader.WatchLog(host,source,generation,log,[display],ct,followActivity:supportsActivityWatch ? false : null);
        async Task<Action?> OnWake(Wake wake) {
            if(wake.LastStatusChange is not {} status || status>generation) return ()=>Changed?.Invoke();
            Exception? error=null; IReadOnlyList<PairInfo> rows=[];
            try {
                if(wake.LivePairs is {} livePairs) {
                    rows=Pairs.Select(p=>{ var live=livePairs.GetValueOrDefault(p.Definition.Id);
                        return p with {Activity=live?.Activity,Phase=live?.Phase,Running=live!=null,ObservationAttached=live?.ObservationAttached ?? false};
                    }).ToArray();
                } else {
                    var page=await Pages<PairInfo,PageFrom>(HostMethods.PairList,a=>new(a,DefinitionOnly:true),ct,host);
                    var byId=page.ToDictionary(p=>p.Definition.Id);
                    rows=Pairs.Select(p=>byId.TryGetValue(p.Definition.Id,out var live) ? p with {
                        Activity=live.Activity, Phase=live.Phase, Running=live.Running,
                        HoldReason=live.HoldReason, ObservationAttached=live.ObservationAttached } : p).ToArray();
                }
                ct.ThrowIfCancellationRequested();
                if(!ReferenceEquals(info,fullInfo)) return null;
                Pairs=rows;
            } catch(Exception e) when(e is IOException or TimeoutException or InvalidDataException or JsonException) {
                error=e;
            }
            ct.ThrowIfCancellationRequested(); consumed=wake.Generation;
            ActivityChanged?.Invoke(rows,error==null ? null : ClientText.Get(ClientKey.HomeLiveUnavailable),ct);
            if(error!=null && writeDiagnostic!=null) await WriteDiagnostic(error.ToString(),ct);
            return null;
        }
        return LogReader.WatchLog(host,source,Math.Max(generation,consumed),target,[..readers],ct,OnWake,RecoverActivity,supportsActivityWatch ? true : null);
    }
    public Task<ApiResult> ListLogsAsync(RunList request,CancellationToken ct) => Call(HostMethods.For<RunList>(),request,ct);
    public async Task<ApiResult> GetRecentRunsAsync(string pair,CancellationToken ct) {
        var rows=await Pages<RunInfo,RunList>(HostMethods.For<RunList>(),a=>new(pair,a),ct);
        foreach(var row in rows) runTargets[row.Log]=new(pair,row.Log);
        return new(ApiResult.Ok,new Page<RunInfo>(rows,null));
    }
    public Task<ApiResult> ReadLines(RunLines target,CancellationToken ct,Func<LinePage,Task<bool>> more) =>
        WithPeer(HostMethods.For<RunLines>(),ct,(pipe,instance,token)=>ReadLines(pipe,instance,target,token,more));

    internal static async Task<ApiResult> ReadLines(Stream pipe,string? instance,RunLines target,CancellationToken token,Func<LinePage,Task<bool>> more) {
        var request=target with { ShowFiles=true };
        while(true) {
            var result=await ApiExchange.Send(pipe,HostMethods.For<RunLines>(),request,instance,token);
            if(!result.IsOk()) return result;
            var page=ApiExchange.Required<LinePage>(result);
            if(page.Next is not {} next) return result with { Value=page };
            if(next<=request.After) return new(ApiResult.Malformed,page);
            if(!await more(page)) throw new OperationCanceledException();
            request=request with { After=next,End=request.End??page.End };
        }
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,RunLines> runTargets=new();
    public async Task<HostStartResult> StartHostAsync(CancellationToken ct) {
        var path=Path.Combine(AppContext.BaseDirectory,InstallerNames.HostExecutable);
        if (SetupClaim.IsHeld(setupClaim)) return new(HostStartStatus.Updating,null);
        using var process = Process.Start(new ProcessStartInfo(path,ResourceNames.HostReadyArgument) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true });
        return new(process!=null && await process.StandardOutput.ReadLineAsync(ct)=="1" ? HostStartStatus.Ready:HostStartStatus.Uncertain,null);
    }
}
