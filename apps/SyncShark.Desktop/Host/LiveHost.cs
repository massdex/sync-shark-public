using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

// The one owner of the host pipe session: discovery, reconnect, checked sends, the bound notice sender and log watches.
internal sealed class LiveHost(string? setupClaimPath = null, string? hostPipe = null, Func<string,EngineSettings,CancellationToken,Task>? writeDiagnostic = null) : IHostClient, IStructuredHost, IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly string setupClaim = setupClaimPath ?? ResourceNames.SetupLockPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private readonly string pipeName = hostPipe ?? PipeName.Name;
    private Task? reconnectWait;
    private int? reconnectAttempt;
    private HostInfo? info;
    private volatile HostInfo? fullInfo;
    private long consumed;
    private CancellationTokenSource? watch;
    internal sealed class Display {
        internal string? Log; internal long Position,Ordinal; internal Action<LiveLinesEventArgs>? Deliver;
        internal Func<Wake,CancellationToken,Task>? Wake;
        internal void Select(string? log,long position,long ordinal) { Log=log; Position=position; Ordinal=ordinal; }
    }
    internal readonly Display Activity=new(), History=new();
    private IReadOnlyList<(RunLines Target,Display Reader)> home=[];
    internal void FollowHome(IReadOnlyList<(RunLines Target,Display Reader)> readers) {
        if(home.Count==0 && readers.Count==0) return;
        StopWatch(); home=readers; RestartWatch();
    }
    private Display? Active => Activity.Deliver!=null && Activity.Log!=null ? Activity : History.Wake!=null ? History : null;
    internal bool FollowingHistory => History.Wake != null && Active?.Log == History.Log;
    internal event Action? FollowChanged;
    private void StopWatch() { watch?.Cancel(); watch=null; }
    internal void Follow(Display display, Action<LiveLinesEventArgs>? deliver, Func<Wake,CancellationToken,Task>? wake = null) {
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
        WithPeer(method,ct,(pipe,instance,token)=>ApiExchange.Send(pipe,method,input,instance,token,output));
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
                if (original == null) return reply = new(ApiResult.Unavailable);
                return reply = await WithPeer(method,ct,async (pipe,instance,token) => {
                    if (instance != original || fullInfo?.Instance != original) return new(ApiResult.Stale);
                    var terminal = await ApiExchange.Send(pipe,method,input,original,token);
                    if (!terminal.IsOk()) return terminal;
                    try { result = ApiExchange.Optional<NoticeActionResult>(terminal); }
                    catch (JsonException) { return new(ApiResult.Unknown); }
                    return result?.Counts == null ? new(ApiResult.Unknown) : terminal with { Value = result };
                },original);
            } catch (OperationCanceledException) { reply = new(ApiResult.Cancelled); throw; }
            finally {
                if (writeDiagnostic != null) {
                    var operation = input is ItemList { View: ItemList.Ignored } ? NoticeOffer.Restore : method;
                    await WriteDiagnostic(ClientText.Format(ClientKey.NoticeBatchLog,DateTimeOffset.UtcNow,operation,
                        Stopwatch.GetElapsedTime(start).TotalMilliseconds,reply.Status,
                        result == null ? reply.Refusal?.ToString() : JsonSerializer.Serialize(result.Counts),result?.Next != null),CancellationToken.None);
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
    private async Task<ApiResult> WithPeer(string method,CancellationToken ct,Func<Stream,string?,CancellationToken,Task<ApiResult>> exchange,string? original = null)
    {
        bool discovery = method == HostMethods.HostGet, listing = method == HostMethods.PairList;
        var current = listing ? info : fullInfo;
        if (!discovery && current?.State != HostInfo.Ready) return new(ApiResult.Unavailable);
        if (!discovery && current?.Methods.Contains(method) != true) return new(ApiResult.Unsupported);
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
                    if (SetupClaim.IsHeld(setupClaim)) return reply = new(ApiResult.Unavailable);
                    if (!discovery && (listing ? info : fullInfo)?.Instance != current?.Instance) return new(ApiResult.Stale);
                }
            }
            using var peer = connected.Peer;
            return reply = connected.Absent ? new(ApiResult.NotRunning) : peer == null ? new(ApiResult.NotTrusted)
                : await exchange(pipe,discovery ? null : current?.Instance,cancel.Token);
        } finally {
            var lostReply = reply?.Status == ApiResult.Unknown && pipe?.IsConnected == false;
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
            if(log==target) readers.Add(display); else _=WatchLog(host,source,generation,log,[display],ct,followActivity:supportsActivityWatch ? false : null);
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
        return WatchLog(host,source,Math.Max(generation,consumed),target,[..readers],ct,OnWake,RecoverActivity,supportsActivityWatch ? true : null);
    }
    // One watch owns cancellation, page delivery and cursor advancement; advancing a cursor separately could skip a partially delivered page.
    internal static async Task<Action?> WatchLog(IStructuredHost host,IHostClient source,long generation,RunLines? target,Display[] readers,CancellationToken ct,Func<Wake,Task<Action?>>? onWake=null,Action? recover=null,bool? followActivity=null) {
        var key=readers.FirstOrDefault()?.Log;
        Action? Recover(string error) {
            if(recover==null) foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],error));
            return recover;
        }
        try {
            long? published = target == null ? null : readers.Min(d => (long?)d.Position);
            while(!ct.IsCancellationRequested) {
                var r=await host.Call(HostMethods.HostWatch,new Watch(generation,target?.Pair,target?.Log,published) {FollowActivity=followActivity},ct);
                if(ct.IsCancellationRequested) return null;
                if(!r.IsOk()) { if(recover==null || r.Status != ApiResult.Unsupported) return Recover(r.ShownReason()??r.Status); return null; }
                var w=ApiExchange.Optional<Wake>(r) ?? throw new InvalidDataException(ApiResult.Malformed);
                var history = readers.FirstOrDefault(d => d.Wake != null);
                if (target != null && history?.Wake is { } receive && w.Available &&
                    (w.Closed || w.Fault != null || w.Position != history.Position)) {
                    await receive(w, ct);
                    if (ct.IsCancellationRequested) return null;
                }
                if(target!=null && w.Position!=published && w.Available && w.Position != null) {
                    try {
                        foreach(var group in readers.Where(d => d.Deliver != null).GroupBy(d=>d.Position).Where(g=>g.Key!=w.Position)) {
                            bool Deliver(LinePage page) => DeliverLines(target,group,page,key,ct);
                            var response=await source.ReadLines(target with {After=group.Key,End=w.Position},ct,page=>Task.FromResult(Deliver(page)));
                            if(ct.IsCancellationRequested) return null;
                            if(response.IsOk()) Deliver((LinePage)response.Value!);
                            else {
                                if (response.Status == ApiResult.Malformed && ApiExchange.Optional<LinePage>(response) is { } partial) Deliver(partial);
                                foreach (var reader in group) reader.Deliver?.Invoke(new(key!, [], response.ShownReason() ?? response.Status));
                                readers = readers.Except(group).ToArray();
                            }
                        }
                    } catch(Exception e) when(e is IOException or InvalidDataException or JsonException or TimeoutException) {
                        if(ct.IsCancellationRequested)return null;
                        foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],e.Message));
                        readers = readers.Where(d => d.Wake != null).ToArray();
                    }
                }
                readers = readers.Where(d => d.Log == key && (d.Deliver != null || d.Wake != null)).ToArray();
                if (readers.Length == 0) target = null;
                if(w.Closed && target!=null){foreach(var reader in readers)reader.Deliver?.Invoke(new(key!,[],closed:true,position:w.Position));target=null;}
                if(target==null && onWake==null) return null;
                if(target!=null && !w.Available && published!=null) foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],w.Fault??ApiResult.Unavailable));
                published=target!=null && w.Available?readers.Min(d=>d.Position):null;
                if(w.Generation!=generation && onWake!=null && await onWake(w) is {} notify) return notify;
                if (history != null && history.Log != key && !readers.Any(d => d.Deliver != null)) return null;
                if (w.Fault != null && (w.Available || history == null)) {
                    target = null;
                    if (onWake == null) return null;
                }
                generation=w.Generation;
            }
        } catch(Exception e) when(e is IOException or OperationCanceledException or TimeoutException or InvalidDataException or JsonException) { if(!ct.IsCancellationRequested) return Recover(e.Message); }
        return null;
    }

    private static bool DeliverLines(RunLines target,IEnumerable<Display> readers,LinePage page,string? key,CancellationToken ct) {
        if(ct.IsCancellationRequested) return false;
        foreach(var reader in readers) {
            var lines=page.Items.Select(row=>new RunLine(++reader.Ordinal,target.Pair,target.Log,row.At,row.Event){RecordEnd=row.RecordEnd,RecordStart=row.RecordStart}).ToArray();
            reader.Position=page.Position;
            reader.Deliver?.Invoke(new(key!,lines,position:page.Position));
        }
        return true;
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
