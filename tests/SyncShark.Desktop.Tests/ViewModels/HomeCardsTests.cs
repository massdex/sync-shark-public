using Massdex.SyncShark.Desktop.ViewModels.Home;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class HomeCardsTests
{
    [Fact]
    public void Home_publishes_counts_and_recent_before_next_page()
    {
        var host=TestSupport.TestHost.CreateHost();
        var release=new TaskCompletionSource<ApiResult>();
        var item=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"));
        var reader=new TestSupport.TestHostProxy(host){ReadPageHook=(target,_)=>target.After==0
            ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(item,2000).ToArray(),2000,2000))) : release.Task};
        var home=new HomeViewModel(host,_=>{},_=>{},_=>{},reader:reader){PreviewCapacity=1};
        try { Assert.Equal(2000,home.Counts[0]); Assert.Single(home.Recent); Assert.NotEmpty(home.Progress); }
        finally { home.StopHistory(); release.SetResult(new(ApiResult.Ok,new LinePage([],2000,null))); }
    }

    [Theory]
    [InlineData(RunEventKind.Effect,"Upload",0)]
    [InlineData(RunEventKind.Effect,"Download",1)]
    [InlineData(RunEventKind.Effect,"DeleteRemote",2)]
    [InlineData(RunEventKind.Effect,"MoveLocal",3)]
    [InlineData(RunEventKind.Effect,"RenameCaseRemote",3)]
    [InlineData(RunEventKind.Failed,"Upload",-1)]
    [InlineData(RunEventKind.Effect,"Record",-1)]
    public void Counts_only_recorded_changes(RunEventKind kind,string operation,int expected) =>
        Assert.Equal(expected,HomeViewModel.Category(new(kind,operation,"file","","")));
}
