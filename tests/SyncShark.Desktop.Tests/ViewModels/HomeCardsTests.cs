using Massdex.SyncShark.Desktop.ViewModels.Home;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class HomeCardsTests
{
    [Fact]
    public void Card_reports_observed_endpoints_and_only_measured_upload_bytes() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account") with { Notices=1 };
        var now=DateTimeOffset.UnixEpoch; var pc=ClientText.Get("ThisPc"); var device=ClientText.Get("PcNoun");
        var operation=new PairActivityInfo(PairActivityKind.Upload,Side.Local,Side.Remote,"Folder/File.txt","folder/File.txt",12,3,9L<<20,20L<<20);
        var card=HomeActivityCard.From(operation,p,now,pc,device);
        Assert.Equal("Uploading File.txt",card.Headline); Assert.Equal(TrayState.NeedsAttention,card.Mark);
        Assert.EndsWith("This PC · Folder/File.txt",card.Read); Assert.EndsWith("Dropbox · folder/File.txt",card.Write);
        Assert.Equal(45,card.Percent); Assert.Contains(ClientText.FormatSize(9UL<<20),card.Bytes); Assert.Contains("3 of 12",card.Batch);
        var download=HomeActivityCard.From(new(PairActivityKind.Download,Side.Remote,Side.Local,"File.txt","File.txt",FileSize:512),p,now,pc,device);
        Assert.Contains("File size: 512 B",download.Note); Assert.Null(download.Bytes); Assert.Null(download.ProgressName);
        Assert.Null(HomeActivityCard.From(operation with {Kind=PairActivityKind.Download},p,now,pc,device).Bytes);
        var wait=HomeActivityCard.From(new(PairActivityKind.WaitForDropbox,RetryAtUtc:now.AddSeconds(30)),p,now,pc,device);
        Assert.Contains("Retry in 30 s",wait.Note); Assert.Null(wait.Bytes); Assert.Null(wait.Read);
        Assert.DoesNotContain("Retry in",HomeActivityCard.From(new(PairActivityKind.WaitForDropbox,RetryAtUtc:now),p,now,pc,device).Note);
        Assert.Equal("Applying 0 changes",HomeActivityCard.From(new(PairActivityKind.Apply,PlannedChanges:0),p,now,pc,device).Headline);
        var retry=HomeActivityCard.From(new(PairActivityKind.WaitForRetry,RetryAtUtc:now.AddSeconds(4),WaitReason:"Connection interrupted"),p,now,pc,device);
        Assert.Contains("Connection interrupted",retry.Headline); Assert.Equal("Retry in 4 s",retry.Note);
        Assert.Null(HomeActivityCard.From(new(PairActivityKind.WaitForObservations,ReadSide:Side.Remote),p,now,pc,device).Note);
        Assert.Equal("Needs attention",HomeActivityCard.From(new(PairActivityKind.Idle),p,now,pc,device).Headline,StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Card_names_the_local_side_with_the_client_word() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        var now=DateTimeOffset.UnixEpoch;
        var folders=new PairActivityInfo(PairActivityKind.CreateFolder,WriteSide:Side.Local,ItemCount:2);
        var both=new PairActivityInfo(PairActivityKind.ReadBoth);
        Assert.Equal("Creating 2 folders on This PC",HomeActivityCard.From(folders,p,now,ClientText.Get("ThisPc"),"PC").Headline);
        Assert.Equal("Reading metadata · This PC and Dropbox",HomeActivityCard.From(both,p,now,ClientText.Get("ThisPc"),"PC").Read);
        Assert.Equal("Creating 2 folders on Phone",HomeActivityCard.From(folders,p,now,"Phone","phone").Headline);
        Assert.Equal("Reading metadata · Phone and Dropbox",HomeActivityCard.From(both,p,now,"Phone","phone").Read);
        Assert.Equal("Writing · Phone",HomeActivityCard.From(folders,p,now,"Phone","phone").Write);
        var counted=new PairActivityInfo(PairActivityKind.ReadBoth,ItemCount:5,DropboxPage:2);
        Assert.Equal("Checking PC changes: 5 items",HomeActivityCard.From(counted with {Kind=PairActivityKind.ReadLocal},p,now,ClientText.Get("ThisPc"),ClientText.Get("PcNoun")).Headline);
        Assert.Equal("Checking phone changes: 5 items · Checking Dropbox changes: page 2",HomeActivityCard.From(counted,p,now,"Phone","phone").Read);
    }

    [Fact]
    public void Card_shows_only_for_rows_whose_state_does_not_hide_it() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account") with {Running=true};
        Assert.True(PairStateMapper.ShowsActivity(p));
        Assert.False(PairStateMapper.ShowsActivity(p with {Definition=p.Definition with {Rules=p.Definition.Rules with {Paused=true}}}));
        Assert.False(PairStateMapper.ShowsActivity(p with {Definition=p.Definition with {LastError="StoredKey"}}));
        Assert.False(PairStateMapper.ShowsActivity(p with {ProblemText="Readable problem"}));
        Assert.False(PairStateMapper.ShowsActivity(p with {Phase="DiskFull"}));
    }

    [Fact]
    public void Each_state_maps_to_its_shared_tone() {
        Assert.Equal([StatusTone.Good,StatusTone.Working,StatusTone.Waiting,StatusTone.Attention,StatusTone.Attention,StatusTone.Attention,StatusTone.Neutral,StatusTone.Neutral],
            new[] {TrayState.Watching,TrayState.Working,TrayState.Waiting,TrayState.NeedsAttention,TrayState.Refused,TrayState.Unreachable,TrayState.Paused,TrayState.Off}.Select(PairStateMapper.Tone));
    }

    [Fact]
    public async Task Rebinding_waits_for_close_and_ignores_late_and_legacy_samples() {
        var a=TestSupport.TestHost.Pair("A","Pair A",@"C:\A","/A","account") with {CurrentLog="a"};
        var b=a with {Definition=a.Definition with {Id="B"},CurrentLog="b"};
        var host=new ReleasedCommandHost([a,b]); var closing=new TaskCompletionSource<ApiResult>();
        Func<PairInfo?,bool>? apply=null; CancellationToken token=default; int starts=0;
        var second=new TaskCompletionSource();
        var home=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}) {SampleActivity=(_,_,display,ct)=>{
            apply=display; token=ct; if(++starts==1) return closing.Task;
            Assert.False(display(b)); second.SetResult(); return Task.FromResult(new ApiResult(ApiResult.Ok)); }};
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",1,["pair.get"],HostInfo.Ready,null,1),[a,b]),false);
        Assert.Equal(0,starts); home.ShowActivity(true); Assert.Equal(1,starts);
        Assert.True(apply!(a with {Activity=new(PairActivityKind.Download,Side.Remote,Side.Local,"A.txt","A.txt")}));
        Assert.Contains("A.txt",home.PairState);
        home.ShowActivity(false); Assert.True(token.IsCancellationRequested); Assert.Null(home.Card);
        home.Selected=b; home.ShowActivity(true); Assert.Equal(1,starts); Assert.False(apply(a));
        closing.SetResult(new(ApiResult.Ok)); await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        home.ShowActivity(false); home.ShowActivity(true); Assert.Equal(2,starts); Assert.Null(home.Card);
    }

    [Fact]
    public void Successful_sample_clears_unavailable_without_a_generation_change() {
        var p=TestSupport.TestHost.Pair("pair","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="log"};
        StatusRead unchanged=new(new(ApiResult.Ok),new("peer",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),[p]);
        var host=new ReleasedCommandHost([p]); var attempts=0; var hold=new TaskCompletionSource<ApiResult>();
        var home=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}) { SampleActivity=(_,_,show,_)=>{
            if(++attempts==1) return Task.FromResult(new ApiResult(ApiResult.Unavailable));
            Assert.True(show(p with {Activity=new(PairActivityKind.ReadFile,Side.Local,ReadPath:"Changed.txt")})); return hold.Task;
        }};
        home.ApplyStatus(unchanged,false); home.ShowActivity(true);
        Assert.Equal("Live activity unavailable",home.PairState); Assert.Equal(1,attempts);
        home.ApplyStatus(unchanged,false);
        Assert.Equal(2,attempts); Assert.Equal("Reading Changed.txt",home.PairState);
        home.ShowActivity(false); hold.SetResult(new(ApiResult.Ok));
    }

    [Fact]
    public async Task Home_publishes_intermediate_counts_and_clears_progress_at_end()
    {
        var host=TestSupport.TestHost.CreateHost();
        var release=new TaskCompletionSource<ApiResult>();
        var item=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"));
        var reader=new TestSupport.TestHostProxy(host){ReadPageHook=(target,_)=>target.After==0
            ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(item,2000).ToArray(),2000,2000))) : release.Task};
        var home=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{},reader:reader){PreviewCapacity=1};
        home.PropertyChanged += (_,e) => { if(e.PropertyName == nameof(home.Pairs)) home.Selected=null; };
        home.Refresh();
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged += (_,e) => { if(e.PropertyName == nameof(home.Progress) && home.Progress.Length == 0) finished.TrySetResult(); };
        try { Assert.NotNull(home.Selected); Assert.Equal(2000,home.Counts[0].Count); Assert.Single(home.Recent); Assert.NotEmpty(home.Progress);
            release.SetResult(new(ApiResult.Ok,new LinePage([],2000,null)));
            await finished.Task;
            Assert.Empty(home.Progress); Assert.True(home.Counts[0].Count>=2000);
        } finally { home.StopHistory(); }
    }

    [Fact]
    public void Nested_folder_activity_shows_only_leaf_and_action()
    {
        const string path="Parent/Child";
        var row=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(
            new(1,"pair","log",null,new(RunEventKind.Effect,"CreateRemoteFolder",path,"","Remote")),new("pair","Pair A",false));
        Assert.Equal("Child",row.Title); Assert.Equal("folder",row.IconName); Assert.Null(row.FileName);
        Assert.Equal("New folder synced to Dropbox",row.Subtitle);
    }

    [Fact]
    public void Root_folder_subtitle_names_the_action_only()
    {
        var row=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(
            new(1,"pair","log",null,new(RunEventKind.Effect,"CreateLocalFolder","Child","","Local")),new("pair","Pair A",false));
        Assert.Equal("Child",row.Title);
        Assert.Equal("New folder synced to PC",row.Subtitle);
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

    [Fact]
    public void A_failed_upload_is_not_counted_as_an_upload() =>
        Assert.Equal(-1,global::SyncShark.Cli.Shared.RunHistory.Category(new(RunEventKind.Effect,"Upload","file","",global::SyncShark.Cli.Shared.RunHistory.Failure)));
}
