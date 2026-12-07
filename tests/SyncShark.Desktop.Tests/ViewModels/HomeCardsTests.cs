using Massdex.SyncShark.Desktop.ViewModels.Home;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class HomeCardsTests
{
    [Fact]
    public async Task Home_publishes_intermediate_counts_and_clears_progress_at_end()
    {
        var host=TestSupport.TestHost.CreateHost();
        var release=new TaskCompletionSource<ApiResult>();
        var item=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"));
        var reader=new TestSupport.TestHostProxy(host){ReadPageHook=(target,_)=>target.After==0
            ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(item,2000).ToArray(),2000,2000))) : release.Task};
        var home=new HomeViewModel(host,_=>{},_=>{},_=>{},reader:reader){PreviewCapacity=1};
        home.PropertyChanged += (_,e) => { if(e.PropertyName == nameof(home.Pairs)) home.Selected=null; };
        home.Refresh();
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged += (_,e) => { if(e.PropertyName == nameof(home.Progress) && home.Progress.Length == 0) finished.TrySetResult(); };
        try { Assert.NotNull(home.Selected); Assert.Equal(2000,home.Counts[0]); Assert.Single(home.Recent); Assert.NotEmpty(home.Progress);
            release.SetResult(new(ApiResult.Ok,new LinePage([],2000,null)));
            await finished.Task;
            Assert.Empty(home.Progress); Assert.True(home.Counts[0]>=2000);
        } finally { home.StopHistory(); }
    }

    [Fact]
    public void Folder_activity_preserves_path_but_titles_the_leaf()
    {
        const string path="Parent/Child";
        var row=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(
            new(1,"pair","log",null,new(RunEventKind.Effect,"CreateRemoteFolder",path,"","Remote")),new("pair","Pair A",false));
        Assert.Equal("Child",row.Title); Assert.Equal("folder",row.IconName); Assert.Null(row.FileName);
        Assert.Equal("Folder created on Dropbox (from PC) · Parent",row.Subtitle); Assert.Equal(path,row.RowToolTip);
    }

    [Fact]
    public void Root_folder_subtitle_names_the_action_only()
    {
        var row=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(
            new(1,"pair","log",null,new(RunEventKind.Effect,"CreateLocalFolder","Child","","Local")),new("pair","Pair A",false));
        Assert.Equal("Child",row.Title);
        Assert.Equal("Folder created on PC (from Dropbox)",row.Subtitle);
    }

    [Fact]
    public async Task Same_history_path_opens_its_own_pair_and_pathless_rows_have_no_file_actions()
    {
        var external=new TestSupport.RecordingExternalActions();
        foreach(var id in new[]{"A","B"}) {
            var p=TestSupport.TestHost.Pair(id,id,@"C:\"+id,"/"+id,"account").Definition;
            var file=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(new(1,id,"log",null,new(RunEventKind.Effect,"Upload","dir/file","","")),new(id,id,false)).WithPathActions(p,external);
            await file.PrimaryCommand!.ExecuteAsync(); await file.CopyPathCommand!.ExecuteAsync();
            var marker=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(new(2,id,"log",null,new(RunEventKind.Stage,"StageRepair","","","")),new(id,id,false)).WithPathActions(p,external);
            Assert.Null(marker.CopyPathCommand); Assert.Null(marker.OpenPathCommand);
        }
        Assert.Equal(new[]{@"C:\A\dir",@"C:\B\dir"},external.OpenedLocalFolders); Assert.Equal(new[]{"dir/file","dir/file"},external.CopiedTexts);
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
        Assert.Equal(expected,global::SyncShark.Cli.Shared.RunHistory.Category(new(kind,operation,"file","","")));
}
