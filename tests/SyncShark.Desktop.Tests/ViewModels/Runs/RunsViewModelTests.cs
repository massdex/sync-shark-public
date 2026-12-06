using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

public sealed class RunsViewModelTests
{
    [Fact]
    public async Task Publishes_matches_before_the_last_page_returns()
    {
        var host=TestHost.CreateHost(); var release=new TaskCompletionSource<ApiResult>();
        var line=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"));
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>q.After==0 ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(line,2000).ToArray(),2000,2000))) : release.Task};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host);
        var load=vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        try { Assert.False(load.IsCompleted); Assert.NotEmpty(vm.Runs); Assert.Equal(DesktopText.Get("ActivityReading"),vm.RunsEmptyState); }
        finally { release.SetResult(new(ApiResult.Ok,new LinePage([],2000,null))); await load; }
        Assert.Null(vm.RunsEmptyState);
    }

    [Theory]
    [InlineData(ApiResult.Ok,"ActivityNoMatch")]
    [InlineData(ApiResult.Unreadable,"ActivityUnreadable")]
    public async Task Empty_and_unreadable_are_distinct(string status,string key)
    {
        var host=TestHost.CreateHost();var proxy=new TestHostProxy(host){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(status,new LinePage([],0,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host);
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.Equal(DesktopText.Get(key),vm.RunsEmptyState);
    }

    [Fact]
    public async Task Failed_effect_keeps_recorded_fields_and_search_reads_the_second_page()
    {
        var host=TestHost.CreateHost();var at=DateTimeOffset.Now;
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,q.After==0?new LinePage([],17,17):new LinePage([new(at,new(RunEventKind.Effect,"Upload","sample.txt","denied","Failed"))],40,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search="denied"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>{Assert.Equal("sample.txt",row.Title);Assert.Contains("Failed",row.Subtitle);Assert.False(row.IsCompletedEffect);Assert.Equal(at,row.Line.At);Assert.Equal(TestHost.DesignPairId,row.Line.Pair);});
    }
    [Fact]
    public async Task Repair_action_limits_rows_to_its_own_span_and_log()
    {
        var host=TestHost.CreateHost(); var at=DateTimeOffset.Now;
        LogLineInfo Line(string text)=>new(at,new(RunEventKind.Stage,text,"","",""));
        var proxy=new TestHostProxy(host){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([Line("before"),new(at,Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples.RepairStart),Line("inside"),new(at,Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples.RepairEnd),Line("after")],5,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Show="AllActivity"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        var marker=vm.Runs.First(row=>row.PrimaryCommand!=null); vm.Detail=marker;
        Assert.Contains(vm.Runs,row=>row.Line.Event.What=="before"); await marker.PrimaryCommand!.ExecuteAsync();
        Assert.Equal(new long[]{4,3,2},vm.Runs.Select(row=>row.Line.Sequence)); Assert.All(vm.Runs,row=>Assert.Equal(marker.Line.Log,row.Line.Log));
    }
}
