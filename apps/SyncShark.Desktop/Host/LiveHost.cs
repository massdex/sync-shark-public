using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

internal sealed class LiveHost : IHostClient, IStructuredHost, IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private HostInfo? info;
    private CancellationTokenSource? watch;
    internal sealed class Display {
        internal string? Log; internal long Position,Ordinal; internal Action<LiveLinesEventArgs>? Deliver;
        internal void Select(string? log,long position,long ordinal) { Log=log; Position=position; Ordinal=ordinal; }
    }
    internal readonly Display Activity=new(), Detail=new();
    private Display? Active => Activity.Deliver!=null && Activity.Log!=null ? Activity : null;
    public RunLines? Following { get; private set; }
    private void StopWatch() { Following=null; watch?.Cancel(); watch=null; }
    internal void Follow(Display display,Action<LiveLinesEventArgs>? deliver) { if (display == Detail) return; StopWatch(); display.Deliver=deliver; RestartWatch(); }
    private void RestartWatch() { if(info?.State!=HostInfo.Ready || watch!=null || lifetime.IsCancellationRequested) return; watch=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); _=WatchState(info.Generation,watch); }

    private readonly int timeout = SettingsParser.Load().HostPipeConnectTimeoutMilliseconds;
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; } = [];
    public string? UnavailableReason => info?.State==HostInfo.Ready?null:info?.Reason??ApiResult.Unavailable;
    public event EventHandler? HostChanged;
    public event Action? Changed;
    public event EventHandler<LiveLinesEventArgs>? LiveLinesReceived { add {} remove {} }
    public void Dispose() => lifetime.Cancel();
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool WaitNamedPipe(string name,uint wait);

    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default, Action<string>? progress=null)
        => Send(method,input,ct,progress == null ? null : row=>progress(row.Text));

    public Task<ApiResult> RepairAsync(RepairPair pair, Action<RunLine> progress, CancellationToken ct)
        => Send("pair.repair",pair,ct,progress);

    private Task<ApiResult> Send<T>(string method,T input,CancellationToken ct,Action<RunLine>? progress)
    {
        var ui=SynchronizationContext.Current;
        long sequence=0;
        return WithPeer(method,ct,(pipe,instance,token)=>ApiExchange.Send(pipe,method,input,instance,token,evt=>{
            if(evt is {} line && progress!=null) {
                var row=new RunLine(++sequence,(input as RepairPair)?.Id,null,null,line);
                if(ui==null) progress(row); else ui.Post(_=>progress(row),null);
            }
            return Task.CompletedTask;
        }));
    }
    private async Task<ApiResult> WithPeer(string method,CancellationToken ct,Func<Stream,string?,CancellationToken,Task<ApiResult>> exchange)
    {
        var current = info;
        if (method != "host.get" && current?.Methods.Contains(method) != true) return new(ApiResult.Unsupported);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        using var pipe = new NamedPipeClientStream(".",PipeName.Name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        async Task<Process?> Connect() {
            await pipe.ConnectAsync(timeout,cancel.Token).ConfigureAwait(false);
            return PeerIdentity.AuthenticatedPeer(pipe);
        }
        Process? peer;
        try { peer = await Connect(); }
        catch (TimeoutException) { return new(!WaitNamedPipe(@"\\.\pipe\"+PipeName.Name,1) && Marshal.GetLastWin32Error()==2 ? ApiResult.NotRunning : ApiResult.Unavailable); }
        using (peer) return peer == null ? new(ApiResult.NotTrusted) : await exchange(pipe,method == "host.get" ? null : current?.Instance,cancel.Token);
    }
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
        var answer=await Call("host.get",new Empty(),ct);
        info=answer.IsOk() ? Value<HostInfo>(answer) : null;
        var rows=info?.State==HostInfo.Ready ? await Pages<PairInfo,PageFrom>("pair.list",a=>new(a),ct) : [];
        Pairs=rows;
        if(info?.State!=HostInfo.Ready) StopWatch(); else RestartWatch();
        foreach(var p in rows) {
            if (p.CurrentLog is {} log) runTargets[log]=new(p.Definition.Id,log);
            foreach(var span in new[]{p.RunningFull,p.LastEndedFull}.OfType<RepairSpan>()) runTargets[SpanKey(span)]=new(p.Definition.Id,span.Log,span.Start,End:span.End);
        }
        return (answer,info,rows);
    }
    internal static string SpanKey(RepairSpan span)=>span.Log+":"+span.Start;
    private async Task WatchState(long generation,CancellationTokenSource owner) {
        var ct=owner.Token;
        try {
            var display=Active; var key=display?.Log; var target=key!=null && runTargets.TryGetValue(key,out var t)?t:null;
            long? published=target==null?null:display!.Position;
            Following=target;
            while(!ct.IsCancellationRequested) {
                var r=await Call("host.watch",new Watch(generation,target?.Pair,target?.Log,published),ct);
                if(ct.IsCancellationRequested) return;
                if(!r.IsOk()) { if(r.Status is not (ApiResult.Unsupported or ApiResult.NotReady)) HostChanged?.Invoke(this,EventArgs.Empty); return; }
                var w=Value<Wake>(r);
                if(target!=null && w.Position!=published && w.Available) {
                    try {
                        bool Deliver(LinePage page) {
                            if(ct.IsCancellationRequested) return false;
                            var lines=page.Items.Select(row=>new RunLine(++display!.Ordinal,target!.Pair,target.Log,row.At,row.Event)).ToArray();
                            display!.Position=page.Position;
                            if(lines.Length!=0) display.Deliver?.Invoke(new(key!,lines));
                            return true;
                        }
                        var response=await ReadLines(target with {After=display!.Position},ct,page=>Task.FromResult(Deliver(page)));
                        if(ct.IsCancellationRequested) return;
                        if(response.IsOk()) Deliver((LinePage)response.Value!);
                        else { if(response.Status==ApiResult.Malformed && ViewModels.HostOutcomeText.Data<LinePage>(response) is {} partial) Deliver(partial); target=null; display.Deliver?.Invoke(new(key!,[],response.Reason??response.Status)); }
                    } catch(Exception e) when(e is IOException or InvalidDataException or JsonException or TimeoutException) {
                        if(ct.IsCancellationRequested)return;
                        target=null; display!.Deliver?.Invoke(new(key!,[],e.Message));
                    }
                }
                if(target!=null && !w.Available && published!=null) display!.Deliver?.Invoke(new(key!,[],ApiResult.Unavailable));
                Following=w.Available?target:null;
                published=target!=null && w.Available?display!.Position:null;
                if(w.Generation!=generation) { Following=null; watch=null; Changed?.Invoke(); return; }
            }
        } catch(Exception e) when(e is IOException or OperationCanceledException or TimeoutException or InvalidDataException) { if(!ct.IsCancellationRequested) HostChanged?.Invoke(this,EventArgs.Empty); }
        finally { if(ReferenceEquals(owner,watch)) { Following=null; watch=null; } owner.Dispose(); }
    }
    public Task<ApiResult> ListLogsAsync(RunList request,CancellationToken ct) => Call("run.list",request,ct);
    public RunLines? HistoryTarget(string runId) => runTargets.GetValueOrDefault(runId);
    public Task<ApiResult> ReadPageAsync(RunLines target,CancellationToken ct) => Call("run.lines",target with {ShowFiles=true},ct);
    public async Task<ApiResult> GetRecentRunsAsync(string pair,CancellationToken ct) {
        var rows=await Pages<RunInfo,RunList>("run.list",a=>new(pair,a),ct);
        foreach(var row in rows) runTargets[row.Log]=new(pair,row.Log);
        return new(ApiResult.Ok,new Page<RunInfo>(rows,null));
    }
    public Task<ApiResult> GetRunLinesAsync(string log,RunLineDetail detail,CancellationToken ct,Func<LinePage,Task<bool>> more) =>
        runTargets.TryGetValue(log,out var target) ? ReadLines(target,ct,more) : Task.FromResult(new ApiResult(ApiResult.Missing));

    private Task<ApiResult> ReadLines(RunLines target,CancellationToken ct,Func<LinePage,Task<bool>> more) =>
        WithPeer("run.lines",ct,async (pipe,instance,token)=> {
            var request=target with { ShowFiles=true };
            while(true) {
                var result=await ApiExchange.Send(pipe,"run.lines",request,instance,token);
                if(!result.IsOk()) return result;
                var page=Value<LinePage>(result);
                if(page.Next is not {} next) return result with { Value=page };
                if(!await more(page)) throw new OperationCanceledException();
                request=request with { After=next };
            }
        });
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,RunLines> runTargets=new();
    public async Task<HostStartResult> StartHostAsync(CancellationToken ct) {
        var path=Path.Combine(AppContext.BaseDirectory,InstallerNames.HostExecutable);
        using var process=Process.Start(new ProcessStartInfo(path,ResourceNames.HostReadyArgument) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true });
        return new(process!=null && await process.StandardOutput.ReadLineAsync(ct)=="1" ? HostStartStatus.Ready:HostStartStatus.Uncertain,null);
    }
}
