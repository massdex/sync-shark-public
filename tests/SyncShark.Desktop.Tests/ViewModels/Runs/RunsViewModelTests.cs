using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

public sealed class RunsViewModelTests
{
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
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>{Assert.Equal("sample.txt",row.Title);Assert.Contains("Failed",row.Subtitle);Assert.Equal(at,row.Line.At);Assert.Equal(TestHost.DesignPairId,row.Line.Pair);});
    }
}
