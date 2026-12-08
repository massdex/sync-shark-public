using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

internal sealed class LiveHost(string? setupClaimPath = null, string? hostPipe = null) : IHostClient, IStructuredHost, IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly string setupClaim = setupClaimPath ?? ResourceNames.SetupLockPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private readonly string pipeName = hostPipe ?? PipeName.Name;
    private Task? setupWait;
    private int? reconnectAttempt;
    private HostInfo? info;
    private CancellationTokenSource? watch;
    internal sealed class Display {
        internal string? Log; internal long Position,Ordinal; internal Action<LiveLinesEventArgs>? Deliver;
        internal void Select(string? log,long position,long ordinal) { Log=log; Position=position; Ordinal=ordinal; }
    }
    internal readonly Display Activity=new(), History=new(), Home=new();
    private Display? Active => Activity.Deliver!=null && Activity.Log!=null ? Activity : History.Deliver!=null ? History : Home.Deliver!=null ? Home : null;
    internal bool FollowingHistory => History.Deliver != null && Active?.Log == History.Log;
    internal event Action? FollowChanged;
    private void StopWatch() { watch?.Cancel(); watch=null; }
    internal void Follow(Display display,Action<LiveLinesEventArgs>? deliver) { if(display.Deliver==null && deliver==null) return; StopWatch(); display.Deliver=deliver; RestartWatch(); FollowChanged?.Invoke(); }
    private void RestartWatch() { if(info?.State!=HostInfo.Ready || watch!=null || lifetime.IsCancellationRequested) return; watch=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); _=WatchState(info.Generation,watch); }

    private readonly EngineSettings settings = SettingsParser.Load();
    private int timeout => settings.HostPipeConnectTimeoutMilliseconds;
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; } = [];
    public string? UnavailableReason => info?.State==HostInfo.Ready?null:info?.Reason??ApiResult.Unavailable;
    public event EventHandler? HostChanged;
    public event Action? Changed;
    /// <summary>The app setting the host receives on each connect.</summary>
    internal Func<bool>? FixWindowsNames { get; init; }
    private (string Instance,bool Value)? settingsSent;
    public event EventHandler<LiveLinesEventArgs>? LiveLinesReceived { add {} remove {} }
    public void Dispose() => lifetime.Cancel();
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool WaitNamedPipe(string name,uint wait);

    public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
    {
        if(input is FolderChildren folder) {
            var result=await Send(method,folder with {Paged=true},ct,null);
            if(result.Status!=ApiResult.Invalid) return result;
            // Older hosts reject unknown request fields; retry this read in its original shape.
        }
        return await Send(method,input,ct,null);
    }

    public Task<ApiResult> RepairAsync(RepairPair pair, Action<RunLine> progress, CancellationToken ct)
    {
        var ui=SynchronizationContext.Current; long sequence=0;
        return StreamAsync("pair.repair",pair,frame=>{
            if(frame.Deserialize<RunEvent?>(ReadJson) is {} line) {
                var row=new RunLine(++sequence,pair.Id,null,null,line);
                if(ui==null) progress(row); else ui.Post(_=>progress(row),null);
            }
            return Task.CompletedTask;
        },ct);
    }
    public Task<ApiResult> StreamAsync<T>(string method,T input,Func<JsonElement,Task> output,CancellationToken ct)=>Send(method,input,ct,output);
    private Task<ApiResult> Send<T>(string method,T input,CancellationToken ct,Func<JsonElement,Task>? output) =>
        WithPeer(method,ct,(pipe,instance,token)=>ApiExchange.Send(pipe,method,input,instance,token,output));
    private async Task<ApiResult> WithPeer(string method,CancellationToken ct,Func<Stream,string?,CancellationToken,Task<ApiResult>> exchange)
    {
        var current = info;
        if (method != "host.get" && current?.Methods.Contains(method) != true) return new(ApiResult.Unsupported);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        using var pipe = new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        async Task<Process?> Connect() {
            await pipe.ConnectAsync(timeout,cancel.Token).ConfigureAwait(false);
            return PeerIdentity.AuthenticatedPeer(pipe);
        }
        Process? peer;
        try { peer = await Connect(); }
        catch (TimeoutException) { return new(!WaitNamedPipe(@"\\.\pipe\"+pipeName,1) && Marshal.GetLastWin32Error()==2 ? ApiResult.NotRunning : ApiResult.Unavailable); }
        using (peer) return peer == null ? new(ApiResult.NotTrusted) : await exchange(pipe,method == "host.get" ? null : current?.Instance,cancel.Token);
    }
    internal Task<ApiResult> Sample(string instance,string pair,Func<PairInfo?,bool> display,CancellationToken ct) =>
        WithPeer("pair.get",ct,(pipe,current,token)=>current==instance ? Sample(pipe,instance,pair,display,TimeProvider.System,token) : Task.FromResult(new ApiResult(ApiResult.Unavailable)));

    internal static async Task<ApiResult> Sample(Stream pipe,string instance,string pair,Func<PairInfo?,bool> display,TimeProvider clock,CancellationToken ct) {
        var input=new PairId(pair,DefinitionOnly:true);
        while(true) {
            ct.ThrowIfCancellationRequested();
            var interval=Task.Delay(TimeSpan.FromSeconds(1),clock,ct);
            var read=ApiExchange.Send(pipe,"pair.get",input,instance,ct);
            if(await Task.WhenAny(read,interval)==interval && !read.IsCompleted && !ct.IsCancellationRequested) display(null);
            var result=await read; ct.ThrowIfCancellationRequested();
            if(!result.IsOk() || !display(Value<PairInfo>(result))) return result;
            await interval;
        }
    }
    internal void RecoverActivity() => HostChanged?.Invoke(this,EventArgs.Empty);
    internal static T Value<T>(ApiResult result) where T:class => result.IsOk() && result.Value is JsonElement json && json.Deserialize<T>(ReadJson) is {} value ? value : throw new InvalidDataException(result.Reason ?? result.Status);
    private static readonly JsonSerializerOptions ReadJson = new(ApiWire.Json) { UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip };
    private async Task<List<T>> Pages<T,U>(string method,Func<string?,U> request,CancellationToken ct)
    {
        List<T> items=[]; string? after=null;
        do { var page=Value<Page<T>>(await Call(method,request(after),ct)); items.AddRange(page.Items); after=page.Next; } while(after!=null);
        return items;
    }
    public async Task<StatusRead> GetStatusAsync(CancellationToken ct)
    {
        if (SetupClaim.IsHeld(setupClaim))
        {
            info = null;
            reconnectAttempt = 0;
            StopWatch();
            if (setupWait is not { IsCompleted: false }) setupWait = RefreshAfterSetup(TimeSpan.FromMilliseconds(timeout), lifetime.Token);
            return StatusRead.Installing;
        }
        var answer=await Call("host.get",new Empty(),ct);
        info=answer.IsOk() ? Value<HostInfo>(answer) : null;
        // A cutover can launch the replacement host after setup releases the lock.
        if (reconnectAttempt is int attempt && (answer.Status is ApiResult.NotRunning or ApiResult.Unavailable || info?.State == HostInfo.Starting))
        {
            if (setupWait is not { IsCompleted: false })
            {
                reconnectAttempt = attempt + 1;
                setupWait = RefreshAfterSetup(settings.Backoff.RetryDelay(attempt), lifetime.Token);
            }
        }
        else reconnectAttempt = null;
        var rows=ReadPairs(info?.State==HostInfo.Ready ? await Pages<PairInfo,PageFrom>("pair.list",a=>new(a),ct) : null);
        if(info?.State!=HostInfo.Ready) StopWatch(); else RestartWatch();
        // The host holds the app settings in memory: each host instance receives the saved value until it has acknowledged that value.
        if(info is {State:HostInfo.Ready} ready && FixWindowsNames?.Invoke() is {} fix && settingsSent!=(ready.Instance,fix) && (await Call("host.setSettings",new HostSettings(fix),ct)).IsOk()) settingsSent=(ready.Instance,fix);
        foreach(var p in rows) {
            if (p.CurrentLog is {} log) runTargets[log]=new(p.Definition.Id,log);
            foreach(var span in new[]{p.RunningFull,p.LastEndedFull}.OfType<RepairSpan>()) runTargets[SpanKey(span)]=new(p.Definition.Id,span.Log,span.Start,End:span.End);
        }
        return new(answer,info,rows);
    }
    private async Task RefreshAfterSetup(TimeSpan delay, CancellationToken ct)
    {
        try { await Task.Delay(delay, ct); while (SetupClaim.IsHeld(setupClaim)) await Task.Delay(timeout, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The status read reports the error. */ }
        setupWait = null;
        if (reconnectAttempt.HasValue) HostChanged?.Invoke(this, EventArgs.Empty);
    }
    internal IReadOnlyList<PairInfo> ReadPairs(IReadOnlyList<PairInfo>? page) {
        if(page!=null) Pairs=page;
        return page ?? [];
    }
    internal static string SpanKey(RepairSpan span)=>span.Log+":"+span.Start;
    private async Task WatchState(long generation,CancellationTokenSource owner) {
        var ct=owner.Token;
        try {
            var display=Active; var key=display?.Log; var target=key!=null && runTargets.TryGetValue(key,out var t)?t:null;
            var readers=new[]{Activity,History,Home}.Where(d=>d.Deliver!=null && d.Log==key).ToArray();
            long? published=target==null?null:readers.Min(d=>d.Position);
            while(!ct.IsCancellationRequested) {
                var r=await Call("host.watch",new Watch(generation,target?.Pair,target?.Log,published),ct);
                if(ct.IsCancellationRequested) return;
                if(!r.IsOk()) { if(r.Status is not (ApiResult.Unsupported or ApiResult.NotReady)) HostChanged?.Invoke(this,EventArgs.Empty); return; }
                var w=Value<Wake>(r);
                if(target!=null && w.Position!=published && w.Available) {
                    try {
                        foreach(var group in readers.GroupBy(d=>d.Position).Where(g=>g.Key!=w.Position)) {
                            bool Deliver(LinePage page) {
                                if(ct.IsCancellationRequested) return false;
                                foreach(var reader in group) {
                                    var lines=page.Items.Select(row=>new RunLine(++reader.Ordinal,target!.Pair,target.Log,row.At,row.Event)).ToArray();
                                    reader.Position=page.Position;
                                    if(lines.Length!=0) reader.Deliver?.Invoke(new(key!,lines));
                                }
                                return true;
                            }
                            var response=await ReadLines(target with {After=group.Key,End=w.Position},ct,page=>Task.FromResult(Deliver(page)));
                            if(ct.IsCancellationRequested) return;
                            if(response.IsOk()) Deliver((LinePage)response.Value!);
                            else { if(response.Status==ApiResult.Malformed && (response.Value is JsonElement json ? json.Deserialize<LinePage>(ReadJson) : response.Value as LinePage) is {} partial) Deliver(partial); foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],response.Reason??response.Status)); target=null; break; }
                        }
                    } catch(Exception e) when(e is IOException or InvalidDataException or JsonException or TimeoutException) {
                        if(ct.IsCancellationRequested)return;
                        target=null; foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],e.Message));
                    }
                }
                if(target!=null && !w.Available && published!=null) foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],ApiResult.Unavailable));
                published=target!=null && w.Available?readers.Min(d=>d.Position):null;
                if(w.Generation!=generation) { watch=null; Changed?.Invoke(); return; }
            }
        } catch(Exception e) when(e is IOException or OperationCanceledException or TimeoutException or InvalidDataException) { if(!ct.IsCancellationRequested) HostChanged?.Invoke(this,EventArgs.Empty); }
        finally { if(ReferenceEquals(owner,watch)) { watch=null; } owner.Dispose(); }
    }
    public Task<ApiResult> ListLogsAsync(RunList request,CancellationToken ct) => Call("run.list",request,ct);
    public RunLines? HistoryTarget(string runId) => runTargets.GetValueOrDefault(runId);
    public async Task<ApiResult> GetRecentRunsAsync(string pair,CancellationToken ct) {
        var rows=await Pages<RunInfo,RunList>("run.list",a=>new(pair,a),ct);
        foreach(var row in rows) runTargets[row.Log]=new(pair,row.Log);
        return new(ApiResult.Ok,new Page<RunInfo>(rows,null));
    }
    public Task<ApiResult> GetRunLinesAsync(string log,RunLineDetail detail,CancellationToken ct,Func<LinePage,Task<bool>> more) =>
        runTargets.TryGetValue(log,out var target) ? ReadLines(target,ct,more) : Task.FromResult(new ApiResult(ApiResult.Missing));

    public Task<ApiResult> ReadLines(RunLines target,CancellationToken ct,Func<LinePage,Task<bool>> more) =>
        WithPeer("run.lines",ct,(pipe,instance,token)=>ReadLines(pipe,instance,target,token,more));

    internal static async Task<ApiResult> ReadLines(Stream pipe,string? instance,RunLines target,CancellationToken token,Func<LinePage,Task<bool>> more) {
        var request=target with { ShowFiles=true };
        while(true) {
            var result=await ApiExchange.Send(pipe,"run.lines",request,instance,token);
            if(!result.IsOk()) return result;
            var page=Value<LinePage>(result);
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
