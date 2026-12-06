using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public sealed class RetainedHistoryTests
{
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
        await gate.ReadHistoryAsync(host,gate.Generation,target,(result,rows)=>{
            statuses.Add(result.Status);
            Assert.Equal(new RunLine(statuses.Count,target.Pair,target.Log,item.At,item.Event),Assert.Single(rows));
        });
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
        var read=gate.ReadHistoryAsync(host,gate.Generation,new("pair","log"),(_,_)=>published=true);
        gate.Advance();
        Assert.True(sent.IsCancellationRequested);
        reply.SetResult(new(ApiResult.Ok,new LinePage([],0,null)));
        await read;
        Assert.False(published);
    }
}
