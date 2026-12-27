using Massdex.SyncShark.Desktop.ViewModels.Home;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using K = SyncShark.Core.Contracts.PairActivityKind;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class HomeCardsTests
{
    /// <summary>Open notices yield to work, but a failed pair still turns both fins red.</summary>
    [Theory, InlineData(K.Upload,false,TrayState.Working), InlineData(K.Idle,false,TrayState.NeedsAttention), InlineData(K.Upload,true,TrayState.NeedsAttention)]
    public void Tray_matches_the_Home_fin(K kind,bool failed,TrayState expected) {
        var pair=TestSupport.TestHost.Pair("a","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="run",Activity=new(kind),Notices=1,ProblemText=failed?"Failed":null};
        var host=new TestSupport.StatusPairsHost(new([pair])); host.Set(pair);
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        var status=new StatusRead(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[pair]);
        home.ApplyStatus(status,false); home.ShowActivity(true);
        Assert.Equal(expected,home.State);
        using var tray=new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null,new TestSupport.SynchronousDispatcher(),null,()=>{},_=>Task.CompletedTask,()=>{}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(status,false,true); Assert.Equal(home.State,tray.State);
        home.ShowActivity(false);
    }

    [Fact]
    public void Card_reports_observed_endpoints_and_only_measured_upload_bytes() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account") with { Notices=1 };
        var now=DateTimeOffset.UnixEpoch; var device=ClientText.Get("LocalDeviceNoun"); var pc=ClientText.Format("ThisDevice",device);
        var operation=new PairActivityInfo(PairActivityKind.Upload,Side.Local,Side.Remote,"Folder/File.txt","folder/File.txt",12,3,9L<<20,20L<<20);
        var card=HomeActivityCard.From(operation,p,now,pc,device);
        Assert.Equal("Uploading File.txt",card.Headline); Assert.Equal(TrayState.Working,PairStateMapper.Map([p with {Activity=operation}]));
        Assert.Equal("Operation: Upload (This PC -> Dropbox)",card.Operation);
        Assert.Equal("File: Folder/File.txt -> folder/File.txt",card.Note);
        Assert.Equal(45,card.Percent); Assert.Contains(ClientText.FormatSize(9UL<<20),card.ProgressText); Assert.Equal("Contents: File 3 of 12 in this upload batch",card.Contents);
        HomeActivityCard Card(PairActivityInfo fact) => HomeActivityCard.From(fact,p,now,pc,device);
        var finish=Card(operation with {Kind=K.FinishUpload,BytesDone=operation.BytesTotal,PlannedChanges=12,ProcessedChanges=2});
        Assert.Equal("Finishing upload of File.txt",finish.Headline); Assert.Equal(100,finish.Percent); Assert.Contains("; 2 of 12 plan items processed",finish.Contents);
        var group=Card(new(K.FinishUpload,ItemCount:2)); Assert.Null(group.ProgressName); Assert.Equal("Contents: 2 files in this request",group.Contents);
        var download=Card(new(K.Download,Side.Remote,Side.Local,"File.txt","File.txt",FileSize:512));
        Assert.Equal("Contents: File size: 512 B",download.Contents); Assert.Null(download.ProgressText); Assert.Null(download.ProgressName);
        Assert.Null(Card(operation with {Kind=K.Download}).ProgressName);
        var wait=Card(new(K.WaitForDropbox,Side.Local,RetryAtUtc:now.AddSeconds(30)));
        Assert.Equal("Retry in 30 s",wait.ProgressText); Assert.Null(wait.ProgressName); Assert.Equal("Reason: Dropbox rate limit; the local scan is still running",wait.Reason);
        Assert.Null(Card(new(K.WaitForDropbox,RetryAtUtc:now)).ProgressText);
        Assert.Equal("Processing this batch",Card(new(K.Apply,PlannedChanges:0)).Headline);
        var retry=Card(new(K.WaitForRetry,RetryAtUtc:now.AddSeconds(4),WaitReason:"Connection interrupted"));
        Assert.Equal("Reason: Connection interrupted",retry.Reason); Assert.Equal("Retry in 4 s",retry.ProgressText);
        Assert.Null(Card(new(K.WaitForObservations,ReadSide:Side.Remote)).Note);
        Assert.Equal("Notices",Card(new(K.Idle)).Headline);
    }

    /// <summary>Plan work never replaces the observed verb or pretends to measure file bytes.</summary>
    [Fact]
    public void Fractions_require_a_real_total_and_the_matching_numerator() {
        var pair=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        HomeActivityCard Card(PairActivityInfo fact) => HomeActivityCard.From(fact,pair,DateTimeOffset.UnixEpoch,"This PC","PC");
        var plan=new PairActivityInfo(K.Apply,PlannedChanges:1000,ProcessedChanges:453);
        Assert.Equal($"Progress: 453 of {1000:N0} plan items processed",Card(plan).ProgressText);
        Assert.Equal("Operation: Process plan",Card(plan).Operation);
        var upload=plan with {Kind=K.Upload,ReadPath="a",BytesDone=0,BytesTotal=10};
        var zero=Card(upload); Assert.Equal(0,zero.Percent); Assert.NotNull(zero.ProgressName); Assert.Equal("Uploading a",zero.Headline);
        Assert.Equal("Progress: 0 B of 10 B for this file",zero.ProgressText);
        foreach(var total in new long?[]{null,-1,0,1}) {
            var running=Card(plan with {PlannedChanges=total}); Assert.Null(running.ProgressName); Assert.Equal("Progress: 453 plan items processed",running.ProgressText);
            var invalid=upload with {BytesDone=2,BytesTotal=total}; Assert.Equal(Card(plan).ProgressText,Card(invalid).ProgressText);
            var bytes=Card(invalid with {ProcessedChanges=null}); Assert.Null(bytes.ProgressName); Assert.Equal("Progress: 2 B uploaded",bytes.ProgressText);
        }
        Assert.Null(Card(plan with {ProcessedChanges=-1}).ProgressText);
        Assert.Null(Card(upload with {BytesDone=-1,ProcessedChanges=null}).ProgressName);
        Assert.Null(Card(plan with {Kind=K.Record,ItemCount=7}).ProgressName);
        Assert.Equal("Saving sync results",Card(plan with {Kind=K.Record}).Headline);
        Assert.Null(Card(new(K.Upload,ReadPath:"a",ItemIndex:2,ItemCount:3)).ProgressName);
    }

    /// <summary>Only moves within a parent are renames.</summary>
    [Theory, InlineData("A/X","a/x",true,true), InlineData("X","Y",false,true),
     InlineData("X","A/X",null,false), InlineData("A/X","B/X",true,false)]
    public void Move_preserves_both_paths(string oldPath,string target,bool? folder,bool rename) {
        var pair=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        var fact=new PairActivityInfo(K.Move,Side.Remote,Side.Remote,oldPath,target) {IsFolder=folder,Reason="Changed on This PC"};
        var card=HomeActivityCard.From(fact,pair,DateTimeOffset.UnixEpoch,"This PC","PC");
        Assert.Equal(!rename?"Moving X":"Renaming X",card.Headline);
        Assert.Equal(!rename?"Operation: Move (Dropbox)":"Operation: Rename (Dropbox)",card.Operation);
        Assert.Equal((folder==null?"Item":folder.Value?"Folder":"File")+": "+oldPath+" -> "+target,card.Note);
        Assert.Null(card.Contents); Assert.Equal("Reason: Changed on This PC",card.Reason);
    }

    /// <summary>Only a wait whose next try is still to come counts down.</summary>
    [Fact]
    public void Only_a_wait_with_a_time_still_to_come_counts_down() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account"); var now=DateTimeOffset.UnixEpoch;
        bool Counts(K kind,DateTimeOffset? due)=>HomeActivityCard.CountsDown(p with {Activity=new(kind,RetryAtUtc:due)},now);
        Assert.True(Counts(K.WaitForRetry,now.AddTicks(1))); Assert.True(Counts(K.WaitForDropbox,now.AddTicks(1)));
        Assert.False(Counts(K.WaitForRetry,now)); Assert.False(Counts(K.WaitForRetry,null)); Assert.False(Counts(K.Upload,now.AddTicks(1)));
        Assert.False(HomeActivityCard.CountsDown(p with {Activity=null},now));
    }

    /// <summary>An idle pair without an attached watcher must show Off rather than imply it is watching.</summary>
    [Fact]
    public void Idle_card_is_green_only_while_the_watcher_is_attached() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account"); var idle=new PairActivityInfo(PairActivityKind.Idle);
        var now=DateTimeOffset.UnixEpoch; var device=ClientText.Get("LocalDeviceNoun"); var pc=ClientText.Format("ThisDevice",device);
        Assert.Equal(TrayState.Watching,PairStateMapper.Map([p with {Activity=idle}]));
        Assert.Equal(ClientText.Get("HomeWatching"),HomeActivityCard.From(idle,p,now,pc,device).Headline);
        var detached=p with {ObservationAttached=false,Activity=idle};
        Assert.Equal(TrayState.Off,PairStateMapper.Map([detached]));
        Assert.Equal(ClientText.Get("Off"),HomeActivityCard.From(idle,detached,now,pc,device).Headline);
    }

    [Fact]
    public void Card_names_the_local_side_with_the_client_word() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        var now=DateTimeOffset.UnixEpoch;
        var folders=new PairActivityInfo(PairActivityKind.CreateFolder,WriteSide:Side.Local,ItemCount:2);
        var both=new PairActivityInfo(PairActivityKind.ReadBoth);
        HomeActivityCard Phone(PairActivityInfo a)=>HomeActivityCard.From(a,p,now,"Phone","phone");
        Assert.Equal("Operation: Create folder (This PC)",HomeActivityCard.From(folders,p,now,ClientText.Format("ThisDevice","PC"),"PC").Operation);
        Assert.Equal("Operation: Read (This PC and Dropbox)",HomeActivityCard.From(both,p,now,ClientText.Format("ThisDevice","PC"),"PC").Operation);
        Assert.Equal("Contents: 2 folders in this request",Phone(folders).Contents);
        Assert.Equal("Operation: Create folder (Phone)",Phone(folders).Operation);
        Assert.Equal("Operation: Read (Phone and Dropbox)",Phone(both).Operation);
        var counted=both with {ItemCount=5,DropboxPage=2};
        Assert.Equal("Checking phone and Dropbox changes",Phone(counted).Headline);
        Assert.Equal("Contents: 5 items in this journal batch",Phone(counted).Contents);
        Assert.Equal("Progress: 5 phone items seen; Dropbox page 2",Phone(counted with {RepairFolder=""}).ProgressText);
        Assert.Equal("Comparing results for this pair",Phone(counted with {Kind=K.Compare,RepairFolder=""}).Headline);
        Assert.Equal("Operation: Free space (Phone)",Phone(new(K.FreeSpace)).Operation);
        Assert.Null(Phone(new(K.PlaceOnline)).Reason); Assert.Equal("Preparing sync",Phone(new(K.Starting)).Headline);
        Assert.Equal("Moving items",Phone(new(K.Move,ItemCount:3)).Headline);
        Assert.Equal("Item: Old",Phone(new(K.Move,ReadPath:"Old")).Note);
        Assert.Equal("File: x",Phone(new(K.Delete,WritePath:"x") {IsFolder=false}).Note);
        Assert.Equal("Waiting for changes",Phone(new(K.WaitForObservations)).Headline);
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

    /// <summary>Stale activity alone must not produce a live Home summary.</summary>
    [Fact]
    public void Summary_requires_a_running_visible_operation_with_a_log() {
        var pair=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account") with {
            CurrentLog="log",Notices=1,Activity=new(K.Upload,ReadPath:"item.txt",ItemCount:2) };
        var now=DateTimeOffset.UnixEpoch;
        var card=HomeActivityCard.Summary(pair,now,"Phone","phone");
        Assert.Equal("Uploading 2 files",card?.Headline);
        const string reason="Cannot save Activity. Check the log drive and write access. Sync will retry.";
        Assert.Equal(reason,global::SyncShark.Core.Contracts.Text.Get(TextKey.WaitActivityWrite));
        var wait=new PairActivityInfo(K.WaitForRetry,RetryAtUtc:now.AddSeconds(4),WaitReason:reason);
        Assert.Equal("Retry in 4 s; "+reason,HomeActivityCard.Summary(pair with {Activity=wait},now,"Phone","phone")?.ProgressText);
        Assert.Equal("Reason: "+reason,HomeActivityCard.From(wait,pair,now,"Phone","phone").Reason);
        Assert.Equal("Retry in 4 s",HomeActivityCard.Summary(pair with {Activity=wait with {WaitReason="private path"}},now,"Phone","phone")?.ProgressText);
        foreach(var hidden in new[] { pair with {Running=false}, pair with {CurrentLog=null},
            pair with {Activity=null}, pair with {ProblemText="Unavailable"} })
            Assert.Null(HomeActivityCard.Summary(hidden,now,"Phone","phone"));
    }

    /// <summary>Only known positive totals have a notice label.</summary>
    [Theory, InlineData(null,null), InlineData(0L,null), InlineData(1L,"1 notice"), InlineData(2L,"2 notices")]
    public void Open_notices_names_only_positive_counts(long? count,string? expected) =>
        Assert.Equal(expected,ClientText.OpenNotices(count));

    /// <summary>One unknown pair makes Home's total unknown, as the tray's; only a known zero or no pair hides the icon.</summary>
    [Theory, InlineData(2L,3L,"5 notices"), InlineData(2L,null,"?"), InlineData(null,null,"?"), InlineData(0L,0L,null)]
    public void Home_shows_an_unknown_notice_total_while_one_pair_is_unknown(long? first,long? second,string? expected) {
        var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {Notices=first};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"},Notices=second};
        var host=new TestSupport.StatusPairsHost(new([a,b])); host.Set(a,b);
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions()) {SelectedPairId=string.Empty};
        Assert.Equal(expected,home.NoticeCountText);
        host.Set(); home.Refresh(); Assert.Null(home.NoticeCountText);
    }

    /// <summary>Home starts on All pairs only when there is a choice, also when the pairs arrive after it is built.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void Home_starts_on_All_pairs_when_there_is_more_than_one(bool listed) {
        var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\A","/A","account"); var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"}};
        HomeViewModel Open(params PairInfo[] pairs) {
            var host=new TestSupport.StatusPairsHost(new(pairs)); if(listed) host.Set(pairs);
            var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
            host.Set(pairs); home.Refresh(); return home;
        }
        var both=Open(a,b); Assert.Equal(string.Empty,both.SelectedPairId); Assert.False(both.SinglePair);
        Assert.Equal("a",Open(a).SelectedPairId);
        both.SelectedPairId="b"; both.Refresh(); Assert.Equal("b",both.SelectedPairId);
    }

    [Fact]
    public void Each_state_maps_to_its_shared_tone() {
        Assert.Equal([StatusTone.Good,StatusTone.Working,StatusTone.Waiting,StatusTone.Attention,StatusTone.Attention,StatusTone.Attention,StatusTone.Neutral,StatusTone.Neutral],
            new[] {TrayState.Watching,TrayState.Working,TrayState.Waiting,TrayState.NeedsAttention,TrayState.Refused,TrayState.Unreachable,TrayState.Paused,TrayState.Off}.Select(PairStateMapper.Tone));
    }

    /// <summary>The visible card follows status for the same run, including missing activity.</summary>
    [Fact]
    public async Task Status_refresh_updates_and_clears_the_visible_card() {
        var state=new FakeHostState(); var host=ReleasedCommandHost.Sample(state);
        state.Runs.Clear();
        var home=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions()) {SelectedPairId=host.Pairs.First().Definition.Id};
        var id=home.Selected!.Definition.Id;
        var pair=TestSupport.TestHost.Pair(id,"Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="log"};
        void Refresh(PairActivityInfo? activity) {
            state.Pairs[id]=pair with {Activity=activity};
            home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),host.Pairs.ToArray()),false);
        }
        int announcements=0; home.Announce+=_=>announcements++;
        Refresh(new(PairActivityKind.ReadFile,Side.Local,ReadPath:"First.txt"));
        Assert.Null(home.Card); home.ShowActivity(true); Assert.Equal("Reading 1 file",home.PairState);
        Refresh(new(PairActivityKind.ReadFile,Side.Local,ReadPath:"Next.txt"));
        Assert.Equal("Next.txt",home.Selected!.Activity!.ReadPath);
        Assert.Equal("Reading 1 file",home.PairState);
        var now=DateTimeOffset.UtcNow; var due=now.AddMinutes(1);
        Refresh(new(PairActivityKind.WaitForRetry,RetryAtUtc:due));
        Assert.True(home.CountdownEnabled);
        await home.Notices.Load; var sends=host.Sends; announcements=0;
        home.UpdateActivity(due.AddSeconds(-2)); Assert.Equal("Retry in 2 s",home.Card?.ProgressText);
        home.UpdateActivity(due.AddSeconds(-1)); Assert.Equal("Retry in 1 s",home.Card?.ProgressText);
        var headline=home.PairState; home.UpdateActivity(due); Assert.Null(home.Card?.ProgressText); Assert.Equal(headline,home.PairState); Assert.False(home.CountdownEnabled);
        Assert.Equal(sends,host.Sends); Assert.Equal(0,announcements);
        Refresh(new(PairActivityKind.WaitForRetry,RetryAtUtc:due.AddSeconds(2))); home.UpdateActivity(due);
        Assert.Equal("Retry in 2 s",home.Card?.ProgressText);
        Assert.True(home.CountdownEnabled);
        home.ShowActivity(false); Assert.Null(home.Card); Assert.False(home.CountdownEnabled);
        state.Pairs[id]=pair with {Activity=new(PairActivityKind.ReadFile,ReadPath:"Hidden.txt")}; home.RefreshActivity();
        Assert.Null(home.Card); home.ShowActivity(true); Assert.Equal("Reading 1 file",home.PairState); Assert.False(home.CountdownEnabled);
        home.ApplyStatus(new(new(ApiResult.Unavailable),null,[]),false); Assert.Null(home.Card); Assert.False(home.CountdownEnabled);
        Refresh(null); Assert.Null(home.Card);
    }

    /// <summary>All pairs shows both operations while preserving command targets and suppressing unchanged notifications.</summary>
    [Fact]
    public async Task All_combines_both_pairs_without_retargeting_commands_or_announcing_unchanged_operations() {
        var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\Pair A","/A","account") with {CurrentLog="first",Activity=new(PairActivityKind.ReadFile,ReadPath:"One.txt"),Notices=1};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"},CurrentLog="second",Activity=new(PairActivityKind.ReadFile,ReadPath:"Two.txt")};
        var commands=new ReleasedCommandHost([a,b]); commands.Items("a").Add(TestSupport.TestHost.Notice("visible","one",null)); commands.Items("b").Add(TestSupport.TestHost.Notice("visible","two",null));
        var host=new TestSupport.StatusPairsHost(commands); host.Set(a,b); string? target=null;
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},id=>target=id, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), (pair,_,_,_)=>target=pair);
        string? heard=null; home.Announce+=message=>heard=message;
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[a,b]),false); home.ShowActivity(true);
        Assert.Equal(string.Empty,home.SelectedPairId); await home.Notices.Load;
        Assert.Equal(new[]{"Pair A","Pair B"},home.Operations.Select(o=>o.Key));
        Assert.True(home.NoticesPage.CanExecute(null));
        home.NoticesPage.Execute(null);
        Assert.Equal(string.Empty,target);
        Assert.Equal(string.Empty,home.SelectedPairId);
        Assert.Equal(new[]{("a","one"),("b","two")},home.Notices.ActivityRows.Select(r=>(r.Target.PairId,r.Target.Item.Path!)));
        Assert.All(home.Notices.ActivityRows,r=>Assert.Null(r.OpenPairCommand)); Assert.Contains("2",home.NoticeCountText); home.RunsPage.Execute(null); Assert.Equal(string.Empty,target);
        host.Set(a with {Notices=0},b);
        home.Refresh();
        target=null; home.NoticesPage.Execute(null);
        Assert.Equal(string.Empty,target);
        host.Set(a,b with {Activity=new(PairActivityKind.Upload,ReadPath:"Two.txt",PlannedChanges:2)}); home.Refresh(); Assert.Equal("Pair B: Uploading 1 file",heard);
        host.Set(a,b with {Activity=new(PairActivityKind.Download,WritePath:"Three.txt",PlannedChanges:2)}); home.Refresh(); Assert.Equal("Pair B: Downloading 1 file",heard);
        host.Set(a,b with {Activity=null,CurrentLog=null,Running=false}); home.Refresh(); Assert.Contains("Pair B:",heard); Assert.Single(home.Operations);
        home.SelectedPairId="a"; Assert.Equal("Reading 1 file",home.PairState); home.ShowActivity(false);
    }

    /// <summary>The notice preview must not issue requests for the previously selected pair.</summary>
    [Fact]
    public async Task Picking_a_new_pair_reads_that_pairs_notice_preview() {
        var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\A","/A","account"); var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"}};
        var host=new TestSupport.StatusPairsHost(new([a,b])); host.Set(a);
        var requests=new System.Collections.Concurrent.ConcurrentQueue<string>(); host.Sent=o=>{if(o is ItemList q) requests.Enqueue(q.Pair);};
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        home.ShowActivity(true); await home.Notices.Load; requests.Clear(); host.Set(a,b); home.Refresh(); home.SelectedPairId="b"; await home.Notices.Load;
        Assert.NotEmpty(requests); Assert.All(requests,id=>Assert.Equal("b",id)); Assert.Equal("b",home.Notices.Pair?.Definition.Id);
    }

    [Fact]
    public async Task Home_publishes_intermediate_counts_and_clears_progress_at_end()
    {
        var host=TestSupport.TestHost.CreateHost();
        var release=new TaskCompletionSource<ApiResult>();
        var item=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"));
        var reader=new TestSupport.TestHostProxy(host){ListLogsHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",DateTime.UtcNow,true)],null))),ReadPageHook=(target,_)=>target.After==0
            ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(item,2000).ToArray(),2000,2000))) : release.Task};
        var home=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader){PreviewCapacity=1,SelectedPairId=host.Pairs.First().Definition.Id};
        home.ShowActivity(true); home.SelectedPairId=null; home.SelectedPairId="absent";
        home.Refresh(); home.Refresh(); Assert.Equal(1,reader.HistoryReads);
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged += (_,e) => { if(e.PropertyName == nameof(home.Progress) && home.Progress.Length == 0) finished.TrySetResult(); };
        try { Assert.NotNull(home.Selected); Assert.Equal(2000,home.Counts[0].Count); Assert.Single(home.Recent); Assert.NotEmpty(home.Progress);
            release.SetResult(new(ApiResult.Ok,new LinePage([],2000,null)));
            await finished.Task;
            Assert.Empty(home.Progress); Assert.Equal(2000,home.Counts[0].Count);
        } finally { home.StopHistory(); }
    }

    /// <summary>Counts include both histories even when only the newest row fits.</summary>
    [Fact]
    public void All_counts_both_histories_but_only_retains_the_newest_viewport_row() {
        var host=TestSupport.TestHost.CreateHost(); var now=DateTimeOffset.Now; var ids=host.Pairs.Select(p=>p.Definition.Id).ToArray();
        var reader=new TestSupport.TestHostProxy(host) {
            ListLogsHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",now.UtcDateTime,true)],null))),
            ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([new(now.AddSeconds(Array.IndexOf(ids,q.Pair)),new(RunEventKind.Effect,"Upload","sample","","ok"))],1,null))) };
        string? opened=null; var home=new HomeViewModel(host,id=>{opened=id;return Task.CompletedTask;},_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader){PreviewCapacity=1,SelectedPairId=ids[0]};
        home.ShowActivity(true); var before=reader.HistoryReads; home.SelectedPairId=string.Empty;
        Assert.Equal(ids.Length,reader.HistoryReads-before); Assert.Equal(ids.Length,home.Counts[0].Count);
        var row=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>(Assert.Single(home.Recent));
        row.OpenPairCommand!.Execute(null); Assert.Equal(ids.Last(),opened); home.StopHistory();
    }

    /// <summary>Returning to Home resumes each visible log at its last consumed position.</summary>
    [Theory, InlineData(1,true), InlineData(2,true), InlineData(2,false)]
    public async Task Visible_history_resumes_each_shown_log_from_its_consumed_cursor(int pairs,bool all) {
        var fake=TestSupport.TestHost.CreateHost(); var now=DateTimeOffset.Now;
        var rows=fake.Pairs.Take(pairs).Select(p=>p with {CurrentLog=p.Definition.Id}).ToArray();
        var host=new TestSupport.StatusPairsHost(new(rows)); host.Set(rows);
        var waits=new Dictionary<string,(TaskCompletionSource<ApiResult> Reply,CancellationToken Token)>();
        int end=2; var consumed=new TaskCompletionSource();
        host.WatchLog=(q,ct)=>{var reply=new TaskCompletionSource<ApiResult>(); waits[q.Pair!]=(reply,ct); if(q.Position==end) consumed.TrySetResult(); return q.Position==2 && end==3 ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(1,end,true))) : reply.Task;};
        var reader=new TestSupport.TestHostProxy(fake){ListLogsHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new(q.Pair,now.UtcDateTime,true)],null))),
            ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,q.After==0 ? new LinePage([],1,null) : new LinePage([new(now,new(RunEventKind.Effect,"Upload",q.Pair,"","ok"))],q.End!.Value,null)))};
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader){PreviewCapacity=pairs*2};
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[Massdex.SyncShark.Desktop.Host.HostMethods.HostWatch],HostInfo.Ready,null,1),rows),false);
        home.SelectedPairId=all ? string.Empty : rows[0].Definition.Id;
        Assert.Empty(waits); Assert.Equal(0,reader.HistoryReads); home.ShowActivity(true);
        var shown=all ? rows : rows[..1]; Assert.Equal(shown.Length,waits.Count);
        foreach(var p in shown) {
            consumed=new(); waits[p.Definition.Id].Reply.SetResult(new(ApiResult.Ok,new Wake(1,2,true))); await consumed.Task;
        }
        Assert.Equal(shown.Length,home.Counts[0].Count); Assert.Equal(shown.Length,home.Recent.Count);
        var old=waits.Values.ToArray(); var before=reader.HistoryReads; home.ShowActivity(false);
        foreach(var (reply,ct) in old) {Assert.True(ct.IsCancellationRequested);reply.TrySetResult(new(ApiResult.Ok,new Wake(1,3,true)));}
        Assert.Equal(before,reader.HistoryReads); end=3; home.ShowActivity(true); home.ShowActivity(true);
        Assert.Equal(before+shown.Length,reader.HistoryReads); Assert.Equal(shown.Length*2,home.Counts[0].Count); Assert.Equal(shown.Length*2,home.Recent.Count);
        Assert.All(waits.Values,w=>Assert.False(w.Token.IsCancellationRequested));
        var resumed=waits.Values.ToArray(); home.SelectedPairId=all ? rows[0].Definition.Id : string.Empty;
        Assert.All(resumed,w=>Assert.True(w.Token.IsCancellationRequested)); Assert.Empty(home.Recent); home.StopHistory();
    }

    /// <summary>A closed log delivers its final effect to Home exactly once, without a reload.</summary>
    [Fact] public void T8_Closed_log_delivers_its_final_effect_once_without_reloading_home(){
        var fake=TestSupport.TestHost.CreateHost();var rows=fake.Pairs.Take(2).Select(p=>p with {CurrentLog=p.Definition.Id}).ToArray();
        var host=new TestSupport.StatusPairsHost(new(rows));host.Set(rows);int lists=0,finals=0;
        var now=DateTimeOffset.Now;var effect=new LogLineInfo(now,new(RunEventKind.Effect,"Upload","entry","","ok"));
        var read=new TestSupport.TestHostProxy(fake){ListLogsHook=(q,_)=>{lists++;return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new(q.Pair,now.UtcDateTime,true)],null)));},
            ReadPageHook=(q,_)=>{if(q.After!=0)finals++;return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([effect],q.After+1,null)));}};
        host.WatchLog=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(q.Generation,2,true){Closed=true}));
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:read){PreviewCapacity=1};
        var info=new HostInfo("peer",ApiWire.Version,[Massdex.SyncShark.Desktop.Host.HostMethods.HostWatch],HostInfo.Ready,null,1);
        home.ApplyStatus(new(new(ApiResult.Ok),info,rows),false);home.SelectedPairId=string.Empty;home.ShowActivity(true);
        Assert.Equal(4,home.Counts[0].Count);Assert.Single(home.Recent);Assert.Null(home.PartialStatus);Assert.Equal(2,finals);Assert.Equal(2,lists);
        var closed=rows.Select(p=>p with{CurrentLog=null}).ToArray();host.Set(closed);home.ApplyStatus(new(new(ApiResult.Ok),info,closed),false);
        Assert.Equal(2,lists);Assert.Equal(4,read.HistoryReads);Assert.Equal(4,home.Counts[0].Count);home.StopHistory();
    }

    /// <summary>Leaving Home cancels every pending preview read, and no pair is queried after it.</summary>
    [Fact]
    public async Task Hiding_Home_cancels_the_pending_preview_reads() {
        var rows=TestSupport.TestHost.CreateHost().Pairs.Take(2).ToArray(); var host=new TestSupport.StatusPairsHost(new(rows)); host.Set(rows);
        var reply=new TaskCompletionSource(); var reads=new List<CancellationToken>(); host.BeforeItems=(_,ct)=>{reads.Add(ct);return reply.Task;};
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions()){SelectedPairId=string.Empty};
        home.ShowActivity(true); home.ShowActivity(false); Assert.Equal(rows.Length,reads.Count); Assert.All(reads,ct=>Assert.True(ct.IsCancellationRequested));
        reply.SetResult(); await home.Notices.Load; Assert.Equal(rows.Length,reads.Count);
    }

    /// <summary>A row action ending while Home is hidden reads nothing and keeps Home's rows, which stay shown while Home reads again.</summary>
    [Fact]
    public async Task A_Home_action_ending_while_hidden_keeps_the_rows_and_reads_nothing() {
        var rows=TestSupport.TestHost.CreateHost().Pairs.Take(2).ToArray(); var inner=new ReleasedCommandHost(rows); var host=new TestSupport.StatusPairsHost(inner); host.Set(rows);
        foreach(var p in rows) inner.Items(p.Definition.Id).Add((new("n/"+p.Definition.Id,"FailLocalInUse","In use.",Actions:["retry","ignore"]),false));
        var lists=0; host.Sent=input=>{ if(input is ItemList) lists++; };
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions()){SelectedPairId=string.Empty};
        home.ShowActivity(true); await home.Notices.Load;
        var shown=home.Notices.ActivityRows.Select(r=>r.Target.Item.Path).ToArray(); var row=home.Notices.ActivityRows.First(r=>r.Target.Item.Path!=null);
        home.ShowActivity(false); var before=lists;
        await home.Notices.Retry.ExecuteAsync(row.Target);
        Assert.Equal(before,lists);
        host.BeforeItems=(_,ct)=>Task.Delay(Timeout.Infinite,ct);
        home.ShowActivity(true);
        Assert.Equal(shown,home.Notices.ActivityRows.Select(r=>r.Target.Item.Path));
    }

    /// <summary>A wake with the live pairs needs no pair pages, even with partial history; one without them reads the light pages.</summary>
    [Theory, InlineData(4,true), InlineData(8,true), InlineData(4,false), InlineData(8,false)]
    public async Task Activity_burst_preserves_history_selection_and_full_facts(int count,bool inline) {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log",Notices=2,HistoryReadable=true};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"}};
        using var live=new LiveHost(); var wire=new TestSupport.StatusPairsHost(new([a,b]));
        var reader=new TestSupport.TestHostProxy(TestSupport.TestHost.CreateHost());
        int full=0,cheap=0,histories=0; bool partial=true;
        reader.StatusHook=_=>{
            var rows=live.ReadPairs([a with {Notices=++full},b]);
            return Task.FromResult(new StatusRead(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,full),rows));
        };
        reader.ListLogsHook=(_,_)=>{histories++;return Task.FromResult(partial ? new ApiResult(ApiResult.Unreadable) : new(ApiResult.Ok,new Page<RunInfo>([],null)));};
        using var shell=new ShellViewModel(reader,new TestSupport.SynchronousDispatcher(),new TestSupport.RecordingDialogService(),new TestSupport.RecordingExternalActions(),live);
        await shell.RefreshAsync(); shell.WindowShown(true); var home=Assert.IsType<HomeViewModel>(shell.CurrentViewModel);
        home.SelectedPairId="a"; Assert.NotNull(home.PartialStatus); var before=histories; var picker=home.PairOptions;
        long cursor=1;
        wire.WatchLog=(q,_)=>{
            if(inline && cursor is 2 or 3) Assert.Equal(cursor==2 ? "Waiting for disk space" : "Reading 1 file",home.PairState);
            Assert.True(q.FollowActivity); Assert.Equal(cursor,q.Generation);cursor++;return Task.FromResult(new ApiResult(ApiResult.Ok,
            new Wake(cursor,null,false) {LastStatusChange=cursor>count+1 ? cursor-1 : 1,
                LivePairs=inline ? new(){["b"]=new("Acting",true,new(PairActivityKind.ReadFile,ReadPath:"b"+cursor)),
                    ["a"]=new(cursor==2 ? "DiskFull" : "Acting",true,new(PairActivityKind.ReadFile,ReadPath:"a"+cursor))} : null}));};
        wire.PairPage=(q,_)=>{
            Assert.True(q.DefinitionOnly);cheap++;
            var row=q.After==null ? b : a;
            var light=row with {Notices=null,HistoryReadable=false,Activity=new(PairActivityKind.ReadFile,ReadPath:row.Definition.Id+cursor)};
            return Task.FromResult(new ApiResult(ApiResult.Ok,System.Text.Json.JsonSerializer.SerializeToElement(new Page<PairInfo>([light],q.After==null ? "next" : null),ApiWire.Json)));
        };
        int logWatches=0;
        if(inline) {
            var mainWatch=wire.WatchLog;
            var tail=new LogReader {Deliver=_=>{}}; tail.Select(new("a","log"),0,0);
            live.Logs.FollowHome([tail]);
            wire.WatchLog=async (q,ct)=>{
                if(q.Log==null) return await mainWatch(q,ct);
                Assert.False(q.FollowActivity); logWatches++; await Task.Delay(Timeout.Infinite,ct); throw new InvalidOperationException();
            };
        }
        Action? changed;
        do {
            changed=await live.Logs.WatchDisplays(wire,reader,cursor,limit.Token).WaitAsync(limit.Token);
            if(cursor<=count+1) changed!();
        } while(cursor<=count+1);
        Assert.Equal(inline ? 1 : 0,logWatches); limit.Cancel();
        Assert.Equal(1,full); Assert.Equal(inline ? 0 : count*2,cheap); Assert.Equal(before,histories); Assert.Same(picker,home.PairOptions);
        Assert.Equal("a"+(count+1),home.Selected!.Activity!.ReadPath); Assert.True(home.Selected!.HistoryReadable); Assert.Equal(1L,home.Selected.Notices);
        home.SelectedPairId="b"; Assert.Equal("b"+(count+1),home.Selected!.Activity!.ReadPath);
        home.SelectedPairId=string.Empty; Assert.Equal(new[]{"Reading 1 file","Reading 1 file"},home.Operations.Select(p=>p.Value.Headline));
        partial=false; Assert.NotNull(changed); changed(); Assert.Equal(2,full); Assert.Null(home.PartialStatus); Assert.Equal(2L,live.Pairs.First().Notices);
    }

    /// <summary>A new run seen first by an activity read still loads its history on the full status wake.</summary>
    [Fact]
    public async Task All_pairs_counts_and_shows_the_second_run_after_an_activity_read() {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10)); var now=DateTimeOffset.Now;
        var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="first"};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"},Running=false,CurrentLog=null};
        var wire=new TestSupport.StatusPairsHost(new([a,b])); using var live=new LiveHost();
        var reader=new TestSupport.TestHostProxy(TestSupport.TestHost.CreateHost()) {
            ListLogsHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>((q.Pair=="a" ? a : b).CurrentLog is {} log ? [new(log,now.UtcDateTime,true)] : [],null))),
            ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([new(now,new(RunEventKind.Effect,"Upload",q.Pair,"","ok"))],1,null))) };
        var home=new HomeViewModel(wire,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader){PreviewCapacity=2};
        void FullStatus() { wire.Set(live.ReadPairs([a,b]).ToArray()); home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[a,b]),false); }
        FullStatus(); home.SelectedPairId=string.Empty; home.ShowActivity(true); Assert.Equal(1,home.Counts[0].Count);
        live.ActivityChanged+=(rows,error,_)=>{ Assert.Null(error); wire.Set(rows.ToArray()); home.RefreshActivity(); };
        live.Changed+=FullStatus;
        wire.PairPage=(page,_)=>{
            Assert.True(page.DefinitionOnly); b=b with {Running=true,CurrentLog="second"};
            return Task.FromResult(new ApiResult(ApiResult.Ok,System.Text.Json.JsonSerializer.SerializeToElement(new Page<PairInfo>([a,b],null),ApiWire.Json)));
        };
        wire.WatchLog=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(q.Generation+1,null,false){LastStatusChange=q.Generation==1 ? 1 : 3}));
        var changed=await live.Logs.WatchDisplays(wire,reader,1,limit.Token).WaitAsync(limit.Token);
        Assert.NotNull(changed); changed(); Assert.Equal(2,home.Counts[0].Count);
        Assert.Contains(home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>(),r=>r.Line.Pair=="b" && r.Line.Log=="second");
        home.StopHistory();
    }

    /// <summary>Both log offsets and the current picker survive a failed page and a later successful page.</summary>
    [Fact]
    public async Task Pending_page_uses_current_picker_and_keeps_the_log_tail() {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var fake=TestSupport.TestHost.CreateHost(); var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log"};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"}}; var wire=new TestSupport.StatusPairsHost(new([a,b]));
        using var live=new LiveHost(); live.ReadPairs([a,b]); var home=new HomeViewModel(live,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:new TestSupport.TestHostProxy(fake){ListLogsHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([],null)))});
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[a,b]),false); home.ShowActivity(true);
        var replies=new List<string?>();live.ActivityChanged+=(_,error,_)=>{replies.Add(error);if(error==null)home.RefreshActivity();};
        var reader=new TestSupport.TestHostProxy(fake){ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([],q.End!.Value,null)))};
        var page=new TaskCompletionSource<ApiResult>(); var target=new RunLines("a","log");live.Logs.Activity.Select(target,0,0);live.Logs.Activity.Deliver=_=>{};
        wire.WatchLog=(q,ct)=>q.Log==null ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(q.Generation+1,null,false) {LastStatusChange=q.Generation<3 ? 1 : 4}))
            : q.Position<3 ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(1,q.Position+1,true))) : new TaskCompletionSource<ApiResult>().Task.WaitAsync(ct);
        int calls=0; wire.PairPage=(_,_)=>++calls==1 ? Task.FromResult(new ApiResult(ApiResult.Failed,Reason:"unreadable")) : page.Task;
        var watching=live.Logs.WatchDisplays(wire,reader,1,limit.Token); Assert.False(watching.IsCompleted); Assert.Equal(ClientText.Get(ClientKey.HomeLiveUnavailable),Assert.Single(replies));
        home.SelectedPairId="b"; var latest=b with {Activity=new(PairActivityKind.ReadFile,ReadPath:"Newest.txt")};
        page.SetResult(new(ApiResult.Ok,System.Text.Json.JsonSerializer.SerializeToElement(new Page<PairInfo>([latest,a],null),ApiWire.Json)));
        Assert.NotNull(await watching.WaitAsync(limit.Token)); Assert.Equal("Newest.txt",home.Selected!.Activity!.ReadPath); Assert.Null(replies.Last());
        Assert.Equal(3,reader.HistoryReads); Assert.Equal(3,live.Logs.Activity.Position); home.StopHistory();
    }

    /// <summary>A cancelled peer's late page cannot replace a reconnect's rows.</summary>
    [Fact]
    public async Task Pending_activity_is_discarded_on_reconnect() {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10)); using var old=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var fake=TestSupport.TestHost.CreateHost(); var row=fake.Pairs.First(); var wire=new TestSupport.StatusPairsHost(new([row]));
        using var live=new LiveHost(); live.ReadPairs([row]); int delivered=0;live.ActivityChanged+=(_,_,_)=>delivered++;
        wire.WatchLog=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(2,null,false) {LastStatusChange=1}));
        var reply=new TaskCompletionSource<ApiResult>();wire.PairPage=(_,_)=>reply.Task;
        var watching=live.Logs.WatchState(wire,fake,1,old); Assert.False(watching.IsCompleted);
        var current=live.ReadPairs([row with {Notices=12}]); Assert.True(old.IsCancellationRequested);
        reply.SetResult(new(ApiResult.Ok,System.Text.Json.JsonSerializer.SerializeToElement(new Page<PairInfo>([row],null),ApiWire.Json)));
        await watching.WaitAsync(limit.Token); Assert.Same(current,live.Pairs); Assert.Equal(0,delivered);
    }

    /// <summary>Readers at the same log position share one tail request.</summary>
    [Fact]
    public async Task Flyout_and_Home_at_the_same_cursor_receive_one_tail_read() {
        var fake=TestSupport.TestHost.CreateHost(); var host=new TestSupport.StatusPairsHost(new([])); using var stop=new CancellationTokenSource();
        var now=DateTimeOffset.Now; var reader=new TestSupport.TestHostProxy(fake){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([new(now,new(RunEventKind.Effect,"Upload","entry","","ok"))],2,null)))};
        var target=new RunLines("pair","log"); using var live=new LiveHost(); var home=new LogReader();
        foreach(var d in new[]{home,live.Logs.Activity}) {d.Select(target,1,0);d.Deliver=e=>Assert.Single(e.Lines);}
        host.WatchLog=(q,_)=>{if(q.Position==2)stop.Cancel();return Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(1,2,true)));};
        live.Logs.FollowHome([home]); live.Logs.Follow(live.Logs.Activity,live.Logs.Activity.Deliver); await live.Logs.WatchDisplays(host,reader,1,stop.Token);
        Assert.Equal(1,reader.HistoryReads); Assert.Equal(1,home.Ordinal); Assert.Equal(1,live.Logs.Activity.Ordinal);
    }

    [Fact]
    public void Nested_folder_activity_shows_only_leaf_and_action()
    {
        const string path="Parent/Child";
        var row=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(
            new(1,"pair","log",null,new(RunEventKind.Effect,"CreateRemoteFolder",path,"","Remote")),new("pair","Pair A"));
        Assert.Equal("Child",row.Title); Assert.Equal("folder",row.IconName); Assert.Null(row.FileName);
        Assert.Equal("New folder synced to Dropbox",row.Subtitle);
    }

    [Fact]
    public void Root_folder_subtitle_names_the_action_only()
    {
        var row=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(
            new(1,"pair","log",null,new(RunEventKind.Effect,"CreateLocalFolder","Child","","Local")),new("pair","Pair A"));
        Assert.Equal("Child",row.Title);
        Assert.Equal("New folder synced to PC",row.Subtitle);
    }

    [Fact]
    public async Task Same_history_path_opens_its_own_pair_and_pathless_rows_have_no_file_actions()
    {
        var external=new TestSupport.RecordingExternalActions();
        foreach(var id in new[]{"A","B"}) {
            var p=TestSupport.TestHost.Pair(id,id,@"C:\"+id,"/"+id,"account").Definition;
            var file=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(new(1,id,"log",null,new(RunEventKind.Effect,"Upload","dir/file","","")),new(id,id)).WithPathActions(p,external);
            await file.PrimaryCommand!.ExecuteAsync(); await file.CopyPathCommand!.ExecuteAsync();
            var deleted=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(new(2,id,"log",null,RunEvent.Parse("Effect\tDeleteLocal\tdir/Archive.zip\t\tLocal\tFolder")),new(id,id)).WithPathActions(p,external);
            await deleted.PrimaryCommand!.ExecuteAsync();
            var marker=new Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel(new(2,id,"log",null,new(RunEventKind.Stage,"StageRepair","","","")),new(id,id)).WithPathActions(p,external);
            Assert.Null(marker.CopyPathCommand); Assert.Null(marker.OpenPathCommand);
        }
        Assert.Equal(new[]{@"C:\A\dir",@"C:\A\dir",@"C:\B\dir",@"C:\B\dir"},external.OpenedLocalFolders); Assert.Equal(new[]{"dir/file","dir/file"},external.CopiedTexts);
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

    /// <summary>Home's recent list through its real read: the newest rows that fit, newest first, each completed with its pair link and path actions; the counts take every change in the period.</summary>
    [Theory, InlineData(2, new[] { "a0", "a2" }), InlineData(0, new string[0])]
    public void Home_keeps_the_newest_completed_rows_that_fit_and_counts_every_change_in_the_period(int capacity, string[] kept) {
        var host=TestSupport.TestHost.CreateHost(); var day=DateTime.Today; var id=host.Pairs.First().Definition.Id;
        LogLineInfo Upload(string path,double hours)=>new(new DateTimeOffset(day.AddHours(hours)),new(RunEventKind.Effect,"Upload",path,"","ok"));
        LogLineInfo[] lines=[Upload("a0",11),Upload("a1",9),Upload("a2",10),Upload("old",-12),Upload("a3",8)];
        var reader=new TestSupport.TestHostProxy(host) {
            ListLogsHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",DateTime.UtcNow,true)],null))),
            ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(q.Pair==id ? lines : [],lines.Length,null))) };
        string? opened=null; var home=new HomeViewModel(host,p=>{opened=p;return Task.CompletedTask;},_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader){PreviewCapacity=capacity};
        home.ShowActivity(true); home.SelectedPairId=string.Empty;
        try {
            Assert.Equal(4,home.Counts[0].Count);
            var rows=home.Recent.Cast<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().ToArray();
            Assert.Equal(kept,rows.Select(r=>r.Line.Event.Path));
            Assert.All(rows,r=>{ Assert.NotNull(r.CopyPathCommand); opened=null; r.OpenPairCommand!.Execute(null); Assert.Equal(id,opened); });
        } finally { home.StopHistory(); }
    }
}
