using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using SyncShark.Core.Store;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Xunit.Abstractions;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public sealed class HomeSamplingTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Slow_success_does_not_publish_an_intermediate_unavailable_sample() {
        var name=Guid.NewGuid().ToString("N"); using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10)); var ct=deadline.Token;
        using var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        using var client=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(ct),client.ConnectAsync(ct));
        var pair=TestHost.Pair("pair","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="log",Activity=new(PairActivityKind.Idle)};
        var seen=new List<PairInfo>();
        var sampling=LiveHost.Sample(client,"peer","pair",row=>{ seen.Add(row); return row.Activity?.Kind==PairActivityKind.Idle; },TimeProvider.System,ct);
        await PipeFrame.ReadAsync(server,ct); await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,pair)),ct);
        await PipeFrame.ReadAsync(server,ct);
        await Task.Delay(TimeSpan.FromSeconds(1.5),ct);
        var changed=pair with {Activity=new(PairActivityKind.Upload)};
        await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,changed)),ct);
        Assert.True((await sampling).IsOk()); Assert.Equal(new[]{PairActivityKind.Idle,PairActivityKind.Upload},seen.Select(row=>row.Activity!.Kind));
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
            var card=HomeActivityCard.From(row.Activity!,pair,DateTimeOffset.UtcNow);
            Assert.Equal(transfer,card.Bytes!=null); return ++rows<samples; },TimeProvider.System,ct);
        await serving; elapsed.Stop(); var bytes=GC.GetTotalAllocatedBytes(true)-allocated;
        output.WriteLine($"offline-pipe transfer={transfer} samples={calls} connections=1 elapsed_ms={elapsed.Elapsed.TotalMilliseconds:F1} duplex_bytes={wire} process_cpu_ms={(process.TotalProcessorTime-cpu).TotalMilliseconds:F2} process_alloc_bytes={bytes}");
        Assert.Equal(samples,rows); Assert.True(reply.IsOk()); Assert.True(elapsed.Elapsed>=TimeSpan.FromSeconds(samples-1));
        } finally { folder.Delete(true); }
    }
}
