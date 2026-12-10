using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using SyncShark.Core.Store;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using SyncShark.Core.Tests.TestDoubles;
using Xunit.Abstractions;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public sealed class HomeSamplingTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Missed_interval_clears_file_and_progress_until_the_pending_reply_arrives() {
        var clock=new FakeTimeProvider();
        // This wall-clock watchdog protects against hangs; only the manual clock makes a sample overdue.
        using var watchdog=new CancellationTokenSource(TimeSpan.FromMinutes(2)); var ct=watchdog.Token;
        var name=Guid.NewGuid().ToString("N");
        using var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        using var client=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(ct),client.ConnectAsync(ct));
        var upload=new PairActivityInfo(PairActivityKind.Upload,Side.Local,Side.Remote,"Dir/Item","Dir/Item",BytesDone:1,BytesTotal:4);
        var pair=TestHost.Pair("pair","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="log"};
        var shown=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleared=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ApiResult>? session=null;
        var home=new HomeViewModel(new ReleasedCommandHost([pair]),_ => Task.CompletedTask,_=>{},_=>{}) {
            SampleActivity=(instance,id,display,token)=>session=LiveHost.Sample(client,instance,id,row=> {
                var keep=display(row);
                if(row==null) cleared.TrySetResult(); else if(row.Activity==upload) shown.TrySetResult();
                return keep && row?.Activity?.Kind!=PairActivityKind.ReadFile;
            },clock,token) };
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),[pair]),false);
        var coarse=home.PairState; var headlines=new List<string>();
        home.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(home.PairState)) headlines.Add(home.PairState); };
        home.ShowActivity(true);
        try {
            Assert.NotNull(session);
            await PipeFrame.ReadAsync(server,ct);
            await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,pair with {Activity=upload})),ct);
            await shown.Task.WaitAsync(ct); Assert.Equal(25,home.Card!.Percent); Assert.Contains("Item",home.PairState);
            Assert.True(clock.AdvanceToNextTimer()); // Permit the next request only after the upload was displayed.
            await PipeFrame.ReadAsync(server,ct);
            Assert.True(clock.AdvanceToNextTimer()); // This request is now outstanding for one display interval.
            await cleared.Task.WaitAsync(ct); Assert.Null(home.Card); Assert.Equal(coarse,home.PairState);
            await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,pair with {Activity=new(PairActivityKind.ReadFile,Side.Local,ReadPath:"Next")})),ct);
            Assert.True((await session.WaitAsync(ct)).IsOk()); Assert.Equal("Reading Next",home.PairState);
            Assert.DoesNotContain("Live activity unavailable",headlines);
        } finally { home.ShowActivity(false); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_visible_session_reuses_its_pipe_and_paces_small_reads(bool transfer) {
        var name=Guid.NewGuid().ToString("N"); const int samples=5;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20)); var ct=timeout.Token;
        using var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        using var client=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(ct),client.ConnectAsync(ct));
        var pair=TestHost.Pair("pair","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="log"};
        var folder=Directory.CreateTempSubdirectory();
        try {
        await using var db=await Db.OpenAsync(Path.Combine(folder.FullName,"sample.db"),ct);
        await db.Pairs.AddAsync(pair.Definition,ct);
        int calls=0,rows=0; long wire=0;
        async Task Serve() {
            while(calls<samples) {
                var frame=await PipeFrame.ReadAsync(server,ct); var request=JsonSerializer.Deserialize<ApiCall>(frame.AsSpan(1),ApiWire.Json)!;
                Assert.Equal("pair.get",request.Method); Assert.Equal("instance",request.Instance);
                Assert.Equal(new PairId("pair",true),request.Params.Deserialize<PairId>(ApiWire.Json));
                var activity=transfer?new(PairActivityKind.Upload,Side.Local,Side.Remote,"Item","Item",1,1,calls,samples):new PairActivityInfo(PairActivityKind.Idle);
                var result=ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,pair with {Definition=db.Pairs.Find(pair.Definition.Id)!,Activity=activity,Notices=null}));
                calls++; wire+=frame.Length+result.Length+2*sizeof(int); await PipeFrame.WriteAsync(server,result,ct);
            }
        }
        var serving=Serve(); using var process=Process.GetCurrentProcess(); var cpu=process.TotalProcessorTime;
        var allocated=GC.GetTotalAllocatedBytes(true); var elapsed=Stopwatch.StartNew();
        var reply=await LiveHost.Sample(client,"instance","pair",row=>{
            if(row==null) return true;
            var card=HomeActivityCard.From(row.Activity!,pair,DateTimeOffset.UtcNow,ClientText.Get("ThisPc"),ClientText.Get("PcNoun"));
            Assert.Equal(transfer,card.Bytes!=null); return ++rows<samples; },TimeProvider.System,ct);
        await serving; elapsed.Stop(); var bytes=GC.GetTotalAllocatedBytes(true)-allocated;
        output.WriteLine($"offline-pipe transfer={transfer} samples={calls} connections=1 elapsed_ms={elapsed.Elapsed.TotalMilliseconds:F1} duplex_bytes={wire} process_cpu_ms={(process.TotalProcessorTime-cpu).TotalMilliseconds:F2} process_alloc_bytes={bytes}");
        Assert.Equal(samples,rows); Assert.True(reply.IsOk()); Assert.True(elapsed.Elapsed>=TimeSpan.FromSeconds(samples-1));
        } finally { folder.Delete(true); }
    }
}
