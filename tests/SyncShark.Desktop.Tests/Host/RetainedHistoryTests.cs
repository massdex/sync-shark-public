using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public sealed class RetainedHistoryTests
{
    [Fact]
    public async Task Live_reader_exchanges_both_pages_on_one_pipe()
    {
        var name=Guid.NewGuid().ToString("N");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)); var ct=timeout.Token;
        using var server=new System.IO.Pipes.NamedPipeServerStream(name,System.IO.Pipes.PipeDirection.InOut,1,System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.Asynchronous);
        using var client=new System.IO.Pipes.NamedPipeClientStream(".",name,System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(ct),client.ConnectAsync(ct));
        var item=new LogLineInfo(DateTimeOffset.UnixEpoch,new(RunEventKind.Effect,"Upload","sample","","ok"));
        async Task Serve() {
            foreach(var after in new[]{0,2000}) {
                var frame=await PipeFrame.ReadAsync(server,ct);
                var request=System.Text.Json.JsonSerializer.Deserialize<ApiCall>(frame.AsSpan(1),ApiWire.Json)!;
                Assert.Equal(after,request.Params.GetProperty("after").GetInt64());
                Assert.False(ApiWire.Input<RunLines>(request.Params).ShowFiles);
                if(after!=0)Assert.Equal(4000,request.Params.GetProperty("end").GetInt64());
                var result=new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(item,2000).ToArray(),after+2000,after==0?2000:null,End:4000));
                await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Result,result),ct);
            }
        }
        var serving=Serve(); int published=0;
        var reply=await Massdex.SyncShark.Desktop.Host.LogReader.ReadPages(client,"instance",new("pair","log"),ct,page=>{ published+=page.Items.Count; return Task.FromResult(true); });
        await serving; Assert.Equal(2000,published); Assert.Equal(2000,Assert.IsType<LinePage>(reply.Value).Items.Count);
    }

    [Fact]
    public async Task Uses_host_offsets_and_preserves_valid_rows_before_a_malformed_record()
    {
        var gate=new FreshnessGate(new SynchronousDispatcher());
        var host=new TestHostProxy(TestHost.CreateHost());
        var target=new RunLines("pair-a","log-b",12,End:90);
        var item=new LogLineInfo(DateTimeOffset.UnixEpoch,new(RunEventKind.Effect,"move","a b","detail","ok"));
        List<long> offsets=[];
        host.ReadPageHook=(request,_)=>{
            Assert.Equal(target with {After=request.After},request);
            offsets.Add(request.After);
            return Task.FromResult(request.After==12 ? new ApiResult(ApiResult.Ok,new LinePage([item],44,44))
                : new ApiResult(ApiResult.Malformed,new LinePage([item],66,null)));
        };
        List<string> statuses=[];
        await LogReader.ReadHistory(host,target,apply=>gate.FinishReadAsync(gate.Generation,apply),(result,rows)=>{
            statuses.Add(result.Status);
            Assert.Equal(new RunLine(statuses.Count,target.Pair,target.Log,item.At,item.Event),Assert.Single(rows));
        },gate.Token);
        Assert.Equal(1,host.HistoryReads);
        Assert.Equal(new long[]{12,44},offsets);
        Assert.Equal(new[]{ApiResult.Ok,ApiResult.Malformed},statuses);
    }

    [Fact]
    public async Task Changing_scope_cancels_read_and_drops_even_a_late_success()
    {
        var gate=new FreshnessGate(new SynchronousDispatcher());
        var reply=new TaskCompletionSource<ApiResult>();
        CancellationToken sent=default;
        var host=new TestHostProxy(TestHost.CreateHost()){ReadPageHook=(_,ct)=>{sent=ct;return reply.Task;}};
        var published=false;
        var generation=gate.Generation;
        var read=LogReader.ReadHistory(host,new("pair","log"),apply=>gate.FinishReadAsync(generation,apply),(_,_)=>published=true,gate.Token);
        gate.Advance();
        Assert.True(sent.IsCancellationRequested);
        reply.SetResult(new(ApiResult.Ok,new LinePage([new(DateTimeOffset.UnixEpoch,new(RunEventKind.Effect,"Upload","late","","ok"))],1,null)));
        await read;
        Assert.False(published);
    }
}
