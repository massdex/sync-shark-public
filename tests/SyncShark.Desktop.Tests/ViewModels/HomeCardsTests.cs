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

    /// <summary>A transfer shows its number, its two sides and the plan; the file, its bytes and its reason stand in the activity rows.</summary>
    [Fact]
    public void A_transfer_counts_its_files_and_names_none() {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account") with { Notices=1 };
        var now=DateTimeOffset.UnixEpoch;
        var operation=new PairActivityInfo(PairActivityKind.Upload,Side.Local,Side.Remote,"Folder/File.txt","folder/File.txt",12,3,9L<<20,20L<<20) {Reason="Missing"};
        HomeActivityCard Card(PairActivityInfo fact) => HomeActivityCard.From(fact,p,now,"This PC","PC");
        var card=Card(operation);
        Assert.Equal("Uploading 12 files",card.Headline);
        Assert.Equal(TrayState.Working,PairStateMapper.Map([p with {Activity=operation}]));
        Assert.Equal("Upload (This PC -> Dropbox)",card.Operation);
        Assert.Equal((Side.Local,Side.Remote),(card.Source,card.Destination));
        NamesNoFile(card);
        // Without a plan nothing is measured that speaks for all its files.
        Assert.Equal((null,null,0d),(card.ProgressText,card.ProgressName,card.Percent));
        var planned=Card(operation with {PlannedChanges=5,ProcessedChanges=2});
        Assert.Equal(("2 of 5","2 of 5 plan items processed",40d),(planned.ProgressText,planned.ProgressName,planned.Percent));
        NamesNoFile(planned);
        var finish=Card(operation with {Kind=K.FinishUpload,BytesDone=operation.BytesTotal});
        Assert.Equal("Finishing upload of 1 file",finish.Headline);
        NamesNoFile(finish);
        var group=Card(new(K.FinishUpload,ItemCount:2));
        Assert.Equal("Finishing upload of 2 files",group.Headline);
        Assert.Null(group.ProgressName);
        var download=Card(new(K.Download,Side.Remote,Side.Local,"File.txt","File.txt",FileSize:512));
        Assert.Equal("Downloading 1 file",download.Headline);
        NamesNoFile(download);
        Assert.Equal("Processing this batch",Card(new(K.Apply,PlannedChanges:0)).Headline);
        Assert.Equal("Notices",Card(new(K.Idle)).Headline);
        static void NamesNoFile(HomeActivityCard card) {
            Assert.Equal((null,null,null),(card.Note,card.Contents,card.Reason));
            Assert.DoesNotContain("File.txt",card.ToString());
            Assert.DoesNotContain("MB",card.ToString());
        }
    }

    /// <summary>A wait for Dropbox says whether the app sends or reads, what waits when the request named it, and counts down.</summary>
    [Theory, InlineData(Side.Remote,"Waiting to send to Dropbox"), InlineData(null,"Waiting to read from Dropbox")]
    public void A_wait_for_Dropbox_names_what_waits_and_counts_down(Side? write,string headline) {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        var now=DateTimeOffset.UnixEpoch;
        var wait=new PairActivityInfo(K.WaitForDropbox,WriteSide:write,ReadPath:"Photos/Hillside.jpg",RetryAtUtc:now.AddSeconds(60));
        var card=HomeActivityCard.From(wait,p,now,"This PC","PC");
        Assert.Equal((headline,"Hillside.jpg","Dropbox is throttling requests","Retrying in 60 s"),(card.Headline,card.Note,card.Reason,card.ProgressText));
        Assert.Null(card.ProgressName);
        var unnamed=HomeActivityCard.From(wait with {ReadPath=null},p,now.AddSeconds(60),"This PC","PC");
        Assert.Equal((headline,null,"Dropbox is throttling requests",null),(unnamed.Headline,unnamed.Note,unnamed.Reason,unnamed.ProgressText));
    }

    /// <summary>While a list of changes is read, the card names the list.</summary>
    [Theory, InlineData(K.ReadLocal,null,"Change journal"), InlineData(K.CheckRemote,null,"Change list"), InlineData(K.ReadBoth,null,"Change journal; Change list"),
     InlineData(K.WaitForObservations,Side.Local,"Change journal"), InlineData(K.WaitForObservations,Side.Remote,"Change list")]
    public void A_read_of_changes_names_the_list(K kind,Side? side,string expected) {
        var p=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        var card=HomeActivityCard.From(new(kind,side),p,DateTimeOffset.UnixEpoch,"This PC","PC");
        Assert.Equal((null,expected),(card.Note,card.Reason));
    }

    private static readonly DateTimeOffset Began=DateTimeOffset.UnixEpoch;
    private static readonly PairActivityInfo Reading=new(K.ReadBoth,DropboxPage:240,RepairFolder:@"C:\Pair A",RepairLocalRows:212400,RepairRemoteRows:402000,
        RepairLocalComplete:false,RepairRemoteComplete:false,RepairStartedAtUtc:Began,RepairFirstSync:true);
    private static HomeActivityCard Scan(PairActivityInfo fact,double seconds=0,bool drive=false) =>
        HomeActivityCard.Summary(Views.PairsPageTests.ServicePair(drive) with {CurrentLog="log",Activity=fact},Began.AddSeconds(seconds),"This PC","PC")!;
    private static (Side?,string,string?,double) Line(HomeActivityCard? side) => (side!.Source,side.Headline,side.ProgressText,side.Percent);

    /// <summary>A first sync and a Repair have one form: what is read, for which folder, and what was found on each side.</summary>
    [Theory, InlineData(true,@"C:\Pair A","First Sync"), InlineData(true,"Documents","First Sync: Documents"),
     InlineData(false,@"C:\Pair A","Repair"), InlineData(false,"Documents","Repair: Documents")]
    public void A_scan_shows_both_sides_and_its_step(bool first,string folder,string headline) {
        var card=Scan(Reading with {RepairFirstSync=first,RepairFolder=folder});
        Assert.Equal(headline,card.Headline);
        Assert.Equal((Side.Local,"Reading files",$"{212400:N0} found so far",0),Line(card.Local));
        Assert.Equal((Side.Remote,"Reading the file list",$"{402000:N0} found so far",0),Line(card.Remote));
        Assert.Equal(("Step 1 of 2. Dropbox page 240, total not known yet.",null,null),(card.ProgressText,card.ProgressName,card.Both));
    }

    /// <summary>Only a side that was read to its end has its sign.</summary>
    [Fact]
    public void A_side_that_ended_has_its_sign_and_the_other_not() {
        var local=Scan(Reading with {RepairLocalRows=251300,RepairLocalComplete=true});
        Assert.Equal((Side.Local,"Files read",$"{251300:N0} found",100),Line(local.Local));
        Assert.Equal(0,local.Remote!.Percent);
        var remote=Scan(Reading with {Kind=K.ReadLocal,DropboxPage=null,RepairRemoteComplete=true});
        Assert.Equal((Side.Remote,"File list read",$"{402000:N0} found",100),Line(remote.Remote));
        Assert.Equal((0,"Step 1 of 2. Total not known yet."),(remote.Local!.Percent,remote.ProgressText));
        var compared=Scan(Reading with {Kind=K.Compare,ItemCount=5,DropboxPage=null,RepairLocalComplete=true,RepairRemoteComplete=true});
        Assert.Equal(("First Sync","Comparing both sides","Step 2 of 2"),(compared.Headline,compared.Both?.Headline,compared.ProgressText));
        Assert.Equal((100,100),(compared.Local!.Percent,compared.Remote!.Percent));
    }

    /// <summary>A Repair of one side has no line for the other.</summary>
    [Fact]
    public void A_side_that_is_not_read_has_no_line() {
        var card=Scan(Reading with {Kind=K.ReadLocal,DropboxPage=null,RepairRemoteRows=null,RepairRemoteComplete=null});
        Assert.NotNull(card.Local);
        Assert.Null(card.Remote);
    }

    /// <summary>The time passed is told in seconds, minutes, then hours; a start in the future counts as now.</summary>
    [Theory, InlineData(40,"40 s"), InlineData(360,"6 min"), InlineData(3600,"1 h 0 min"), InlineData(4320,"1 h 12 min"), InlineData(93600,"26 h 0 min"), InlineData(-5,"0 s")]
    public void The_time_passed_is_told(double seconds,string expected) =>
        Assert.Equal("Running for "+expected,Scan(Reading,seconds).Running);

    /// <summary>After the comparison the usual line has the time beside it, and no line of a side.</summary>
    [Fact]
    public void The_time_stands_beside_the_usual_line() {
        var copy=new PairActivityInfo(K.Download,Side.Remote,Side.Local,ItemCount:3,PlannedChanges:20,ProcessedChanges:5,RepairStartedAtUtc:Began);
        var card=Scan(copy,4320);
        Assert.Equal(("Downloading 3 files","5 of 20","Running for 1 h 12 min"),(card.Headline,card.ProgressText,card.Running));
        Assert.Equal((null,null,null),(card.Local,card.Remote,card.Both));
        Assert.Equal(card with {Running=null},Scan(copy with {RepairStartedAtUtc=null}));
    }

    /// <summary>A wait for the service or for the next try keeps what was found and counts down in the place of the step.</summary>
    [Theory, InlineData(K.WaitForDropbox,"Waiting to read from Dropbox"), InlineData(K.WaitForRetry,"Waiting to retry")]
    public void A_wait_during_a_scan_keeps_both_numbers(K kind,string title) {
        var wait=Reading with {Kind=kind,DropboxPage=null,RetryAtUtc=Began.AddSeconds(4)};
        var card=Scan(wait);
        Assert.Equal((title,"Retrying in 4 s"),(card.Headline,card.ProgressText));
        Assert.Equal(($"{212400:N0} found so far",$"{402000:N0} found so far"),(card.Local?.ProgressText,card.Remote?.ProgressText));
        Assert.Equal("Step 1 of 2. Total not known yet.",Scan(wait,4).ProgressText);
    }

    /// <summary>The form names the service of the pair.</summary>
    [Fact]
    public void A_scan_names_the_service_of_the_pair() {
        var card=Scan(Reading,drive:true);
        Assert.Equal("Step 1 of 2. Google Drive page 240, total not known yet.",card.ProgressText);
        Assert.Equal(ClientKey.GoogleDrive,card.Remote?.Service);
    }

    /// <summary>Two pairs at once have a form each; the clock draws them only when a text changes and asks the host nothing.</summary>
    [Fact]
    public async Task Two_scans_have_their_own_form_and_the_same_text_draws_nothing() {
        var a=TestSupport.TestHost.Pair("a","Pair A",@"C:\Pair A","/A","account") with {CurrentLog="first",Activity=Reading};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"},CurrentLog="second",Activity=Reading with {RepairFirstSync=false,RepairFolder="Documents",RepairLocalRows=7}};
        var commands=new ReleasedCommandHost([a,b]);
        var host=new TestSupport.StatusPairsHost(commands);
        host.Set(a,b);
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{},new RecordingDialogService(),new WpfUiDispatcher(),new RecordingExternalActions());
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[a,b]),false);
        home.ShowActivity(true);
        await home.Notices.Load;
        Assert.True(home.CountdownEnabled);
        home.UpdateActivity(Began.AddMinutes(6));
        Assert.Equal(new[]{("Pair A","First Sync",$"{212400:N0} found so far"),("Pair B","Repair: Documents","7 found so far")},
            home.Operations.Select(o=>(o.Key,o.Value.Headline,o.Value.Local?.ProgressText ?? string.Empty)));
        var sends=commands.Sends;
        var drawn=0;
        home.PropertyChanged+=(_,e)=>{
            if(e.PropertyName==nameof(home.Operations)) drawn++;
        };
        home.UpdateActivity(Began.AddMinutes(6).AddSeconds(59));
        Assert.Equal(0,drawn);
        home.UpdateActivity(Began.AddMinutes(7));
        Assert.Equal((1,sends),(drawn,commands.Sends));
        Assert.All(home.Operations,o=>Assert.Equal("Running for 7 min",o.Value.Running));
        host.Set(a with {Definition=a.Definition with {Rules=a.Definition.Rules with {Paused=true}}},b with {Activity=new(K.Idle)});
        home.Refresh();
        Assert.Equal(("Paused",null),(Assert.Single(home.Operations).Value.Headline,home.Operations[0].Value.Running));
        Assert.False(home.CountdownEnabled);
        home.ShowActivity(false);
    }

    /// <summary>Plan work never replaces the observed verb or pretends to measure file bytes.</summary>
    [Fact]
    public void Fractions_require_a_real_total_and_the_matching_numerator() {
        var pair=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        HomeActivityCard Card(PairActivityInfo fact) => HomeActivityCard.From(fact,pair,DateTimeOffset.UnixEpoch,"This PC","PC");
        var plan=new PairActivityInfo(K.Apply,PlannedChanges:1000,ProcessedChanges:453);
        Assert.Equal($"453 of {1000:N0}",Card(plan).ProgressText);
        Assert.Equal("Process plan",Card(plan).Operation);
        foreach(var total in new long?[]{null,-1,0,1}) {
            var running=Card(plan with {PlannedChanges=total});
            Assert.Null(running.ProgressName);
            Assert.Equal("453 plan items processed",running.ProgressText);
            // The bytes of one file change nothing in the plan beside them.
            var beside=Card(plan with {Kind=K.Upload,ReadPath="a",BytesDone=2,BytesTotal=total});
            Assert.Equal(($"453 of {1000:N0}",100*(453d/1000)),(beside.ProgressText,beside.Percent));
        }
        Assert.Null(Card(plan with {ProcessedChanges=-1}).ProgressText);
        foreach (var kind in new[] { K.Record, K.Compare, K.WaitForDropbox })
        {
            var row = HomeActivityCard.From(plan with { Kind = kind }, pair, DateTimeOffset.UnixEpoch, "This PC", "PC");
            Assert.Equal($"453 of {1000:N0}", row.ProgressText);
            Assert.Equal($"453 of {1000:N0} plan items processed", row.ProgressName);
            Assert.Equal(100 * (453d / 1000), row.Percent);
        }
        Assert.Equal("Saving sync results",Card(plan with {Kind=K.Record}).Headline);
        Assert.Null(Card(new(K.Upload,ReadPath:"a",ItemIndex:2,ItemCount:3)).ProgressName);
    }

    /// <summary>A move within a parent is a rename and shows both names; another move shows the new path.</summary>
    [Theory, InlineData("A/X","a/x",true,"X -> x"), InlineData("X","Y",true,"X -> Y"),
     InlineData("X","A/X",false,"X -> A/X"), InlineData("A/X","B/X",false,"X -> B/X")]
    public void Move_preserves_both_paths(string oldPath,string target,bool rename,string note) {
        var pair=TestSupport.TestHost.Pair("A","Pair A",@"C:\Pair","/Pair","account");
        var fact=new PairActivityInfo(K.Move,Side.Remote,Side.Remote,oldPath,target) {Reason="Changed on This PC"};
        var card=HomeActivityCard.From(fact,pair,DateTimeOffset.UnixEpoch,"This PC","PC");
        Assert.Equal(!rename?"Moving 1 item":"Renaming 1 item",card.Headline);
        Assert.Equal(!rename?"Move (Dropbox)":"Rename (Dropbox)",card.Operation);
        Assert.Equal(note,card.Note);
        Assert.Equal("Changed on This PC",card.Reason);
        Assert.Equal(oldPath+" -> "+target+Environment.NewLine+card.Reason,card.Contents);
    }

    /// <summary>The tray shows only the title, so its title names the file.</summary>
    [Fact]
    public void The_tray_keeps_the_name_in_its_title() {
        var pair=TestSupport.TestHost.Pair("a","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="run",Activity=new(K.Upload,ReadPath:"Folder/File.txt",ItemCount:12)};
        using var tray=new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null,new TestSupport.SynchronousDispatcher(),null,()=>{},_=>Task.CompletedTask,()=>{}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[pair]),false,true);
        Assert.Equal("Sync Shark - Uploading File.txt",tray.Tooltip);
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
        Assert.Equal("Create folder (This PC)",HomeActivityCard.From(folders,p,now,ClientText.Format("ThisDevice","PC"),"PC").Operation);
        Assert.Equal("Read (This PC and Dropbox)",HomeActivityCard.From(both,p,now,ClientText.Format("ThisDevice","PC"),"PC").Operation);
        Assert.Equal("Creating 2 folders",Phone(folders).Headline);
        Assert.Equal("Create folder (Phone)",Phone(folders).Operation);
        Assert.Equal("Read (Phone and Dropbox)",Phone(both).Operation);
        var counted=both with {ItemCount=5,DropboxPage=2};
        Assert.Equal("Checking phone and Dropbox changes",Phone(counted).Headline);
        Assert.Equal("5 items in this journal batch; Dropbox page 2",Phone(counted).ProgressText);
        Assert.Equal("Dropbox page 2",Phone(counted with {ItemCount=0}).ProgressText);
        Assert.Equal("Free space (Phone)",Phone(new(K.FreeSpace)).Operation);
        Assert.Null(Phone(new(K.PlaceOnline)).Reason);
        Assert.Equal("Preparing sync",Phone(new(K.Starting)).Headline);
        Assert.Equal("Moving 3 items",Phone(new(K.Move,ItemCount:3)).Headline);
        Assert.Equal("Old",Phone(new(K.Move,ReadPath:"Old")).Note);
        Assert.Equal("x",Phone(new(K.Delete,WritePath:"x") {IsFolder=false}).Note);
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
        // A wait of the whole pair says why; the notice of a single file has its reason.
        foreach(var why in new[]{reason,"This PC cannot watch any more folders."}) {
            var whole=HomeActivityCard.Summary(pair with {Activity=wait with {WaitReason=why}},now,"Phone","phone")!;
            Assert.Equal(("Retrying in 4 s",why,why,null),(whole.ProgressText,whole.Reason,whole.Contents,whole.Note));
        }
        var single=HomeActivityCard.Summary(pair with {Activity=wait with {ReadPath="Folder/item.txt",IsFolder=false}},now,"Phone","phone")!;
        Assert.Equal(("Retrying in 4 s",null,"item.txt"),(single.ProgressText,single.Reason,single.Note));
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
        home.UpdateActivity(due.AddSeconds(-2)); Assert.Equal("Retrying in 2 s",home.Card?.ProgressText);
        home.UpdateActivity(due.AddSeconds(-1)); Assert.Equal("Retrying in 1 s",home.Card?.ProgressText);
        var headline=home.PairState; home.UpdateActivity(due); Assert.Null(home.Card?.ProgressText); Assert.Equal(headline,home.PairState); Assert.False(home.CountdownEnabled);
        Assert.Equal(sends,host.Sends); Assert.Equal(0,announcements);
        Refresh(new(PairActivityKind.WaitForRetry,RetryAtUtc:due.AddSeconds(2))); home.UpdateActivity(due);
        Assert.Equal("Retrying in 2 s",home.Card?.ProgressText);
        Assert.True(home.CountdownEnabled);
        home.ShowActivity(false); Assert.Null(home.Card); Assert.False(home.CountdownEnabled);
        state.Pairs[id]=pair with {Activity=new(PairActivityKind.ReadFile,ReadPath:"Hidden.txt")}; home.RefreshActivity();
        Assert.Null(home.Card); home.ShowActivity(true); Assert.Equal("Reading 1 file",home.PairState); Assert.False(home.CountdownEnabled);
        home.ApplyStatus(new(new(ApiResult.Unavailable),null,[]),false); Assert.Null(home.Card); Assert.False(home.CountdownEnabled);
        Refresh(null); Assert.Null(home.Card);
    }

    /// <summary>Home over running files whose status is told once: every later number can only come from a reading of the running rows.</summary>
    private sealed class RunningFiles : IDisposable {
        private readonly FakeHostState state=new();
        private readonly ReleasedCommandHost host;
        private readonly string[] ids;
        private readonly List<PairActivitySlot.WorkingFile> files=[];
        internal readonly HomeViewModel Home;
        internal readonly List<string> Said=[];

        internal RunningFiles(int capacity=10) {
            host=ReleasedCommandHost.Sample(state);
            state.Runs.Clear();
            ids=[..host.Pairs.Take(2).Select(p=>p.Definition.Id)];
            state.Pairs.Clear();
            Home=new(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions()) {SelectedPairId=string.Empty,PreviewCapacity=capacity};
            Home.PropertyChanged+=(_,e)=>{
                if(e.PropertyName==nameof(Home.Operations)) Said.Add(Words());
            };
        }

        internal PairActivitySlot.WorkingFile[] Pair(int index,K kind,int? told,params (Op Op,long Done)[] work) {
            var id=ids[index];
            var run=new FakeRunState("live-"+id,id,RunHistory.AutoSync,LogLine.Automatic,DateTimeOffset.UtcNow);
            state.Runs.Add(run.RunId,run);
            PairActivitySlot.Current.Value=run.Activity;
            var begun=work.Select((item,number)=>{
                var file=new PairActivitySlot.WorkingFile();
                file.Start(item.Op,$"Folder/{number}.txt",total:item.Op==Op.DeleteLocal ? null : 1024);
                file.Update(item.Done);
                return file;
            }).ToArray();
            files.AddRange(begun);
            state.Pairs[id]=TestSupport.TestHost.Pair(id,index==0 ? "Pair A" : "Pair B",@"C:\Pair","/Pair","account") with {CurrentLog=run.RunId,Activity=new(kind,WritePath:"Folder/0.txt",ItemCount:told,BytesTotal:1024)};
            return begun;
        }

        internal bool Present {
            get => host.Present;
            set => host.Present=value;
        }

        internal string Words() => string.Join("; ",Home.Operations.Select(o=>o.Key+": "+o.Value.Headline).Order());

        internal void Show() {
            Home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),host.Pairs.ToArray()),false);
            Home.ShowActivity(true);
        }

        /// <summary>Runs the step in the reading that first shows running rows, so that the next reading sees all of it.</summary>
        internal void AfterFirstReading(Action step) {
            bool done=false;
            Home.PropertyChanged+=(_,e)=>{
                if(done || e.PropertyName!=nameof(Home.Recent) || !Home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Any(row=>row.Line.IsWorking)) return;
                done=true;
                step();
            };
        }

        internal async Task Says(string expected) {
            await Until(()=>Words()==expected);
            Assert.Equal(expected,Words());
        }

        internal async Task Until(Func<bool> reached) {
            var told=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Look() {
                if(reached()) told.TrySetResult();
            }
            Home.PropertyChanged+=(_,_)=>Look();
            Look();
            await Task.WhenAny(told.Task,Task.Delay(TimeSpan.FromSeconds(10)));
        }

        public void Dispose() {
            Home.ShowActivity(false);
            Home.StopHistory();
            foreach(var file in files) file.Dispose();
        }
    }

    /// <summary>Files that have moved before the first reading and then stand still are counted at that reading, for each pair in its own direction.</summary>
    [Fact]
    public async Task The_first_reading_counts_files_that_stand_still() {
        using var running=new RunningFiles();
        running.Pair(0,K.Download,null,(Op.Download,512),(Op.Download,512),(Op.Download,512),(Op.Download,0));
        running.Pair(1,K.Upload,null,(Op.Upload,512),(Op.Upload,512));
        running.Show();
        await running.Says("Pair A: Downloading 4 files; Pair B: Uploading 2 files");
    }

    /// <summary>Even a tiny download can finish before its first progress reading. A deletion never counts.</summary>
    [Theory, InlineData(false,3), InlineData(true,2)]
    public async Task Downloads_count_from_the_start_until_they_end(bool ended,int expected) {
        using var running=new RunningFiles();
        var files=running.Pair(0,K.Download,null,(Op.Download,0),(Op.Download,0),(Op.Download,0),(Op.DeleteLocal,0));
        if(ended) running.AfterFirstReading(files[0].Dispose);
        running.Show();
        await running.Says($"Pair A: Downloading {expected} files");
    }

    /// <summary>A pair that sends and receives at once counts the files of the direction it shows.</summary>
    [Fact]
    public async Task Up_and_down_in_one_pair_count_the_shown_direction() {
        using var running=new RunningFiles();
        running.Pair(0,K.Download,null,(Op.Download,512),(Op.Upload,512),(Op.Keep,512));
        running.Show();
        await running.Says("Pair A: Downloading 2 files");
    }

    /// <summary>A file that ends takes the number down although the oldest file stays as it is and the status still tells the old number.</summary>
    [Fact]
    public async Task A_file_that_ends_lowers_the_number() {
        using var running=new RunningFiles();
        var files=running.Pair(0,K.Download,3,(Op.Download,512),(Op.Download,512),(Op.Download,512));
        running.AfterFirstReading(files[2].Dispose);
        running.Show();
        await running.Says("Pair A: Downloading 2 files");
    }

    /// <summary>Several files that were read whole in one reading change the card once.</summary>
    [Fact]
    public async Task One_reading_redraws_the_card_once() {
        using var running=new RunningFiles();
        var files=running.Pair(0,K.Upload,null,(Op.Upload,0),(Op.Upload,0),(Op.Upload,0),(Op.Upload,0));
        running.AfterFirstReading(()=>{
            running.Said.Clear();
            foreach(var file in files.Take(2)) file.Update(1024);
        });
        running.Show();
        await running.Says("Pair A: Uploading 2 files");
        Assert.Equal(["Pair A: Uploading 4 files","Pair A: Uploading 2 files"],running.Said);
    }

    /// <summary>An incomplete list cannot lower the download count or change the upload count reported by status.</summary>
    [Theory, InlineData(K.Download,Op.Download,2,ActivityFilter.FileChanges,3), InlineData(K.Download,Op.Download,10,ActivityFilter.Runs,3),
        InlineData(K.Upload,Op.Upload,2,ActivityFilter.FileChanges,3), InlineData(K.Upload,Op.Upload,2,ActivityFilter.FileChanges,1)]
    public async Task A_list_without_every_file_keeps_the_number_of_the_status(K kind,Op op,int capacity,string show,int told) {
        using var running=new RunningFiles(capacity);
        var expected=$"Pair A: {(kind==K.Upload ? "Uploading" : "Downloading")} {told} {(told==1 ? "file" : "files")}";
        running.Pair(0,kind,told,(op,512),(op,512),(op,512));
        running.Home.Show=show;
        running.Show();
        await running.Says(expected);
        Assert.Equal(show==ActivityFilter.Runs ? 0 : capacity,running.Home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Count(row=>row.Line.IsWorking));
        running.Home.UpdateActivity();
        Assert.Equal(expected,running.Words());
    }

    /// <summary>While the running rows cannot be read the status number stands, and only a good reading counts the rows again.</summary>
    [Fact]
    public async Task A_failed_reading_leaves_the_number_of_the_status_until_a_good_one_counts_again() {
        using var running=new RunningFiles();
        running.Pair(0,K.Download,3,(Op.Download,512));
        running.Show();
        await running.Says("Pair A: Downloading 1 file");
        running.Present=false;
        await running.Says("Pair A: Downloading 3 files");
        running.Home.Reload();
        await running.Until(()=>running.Home.ErrorMessage!=null);
        Assert.NotNull(running.Home.ErrorMessage);
        running.Home.UpdateActivity();
        Assert.Equal("Pair A: Downloading 3 files",running.Words());
        // The same rows as before the failure.
        running.Present=true;
        running.Home.Reload();
        await running.Says("Pair A: Downloading 1 file");
        Assert.Null(running.Home.ErrorMessage);
    }

    private static async Task<string> UploadSays(int told,int ended,params long[] done) {
        using var running=new RunningFiles();
        var files=running.Pair(0,K.Upload,told,done.Select(bytes=>(Op.Upload,bytes)).ToArray());
        long[] Rows()=>running.Home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Where(row=>row.Line.IsWorking).Select(row=>row.Line.Sequence).ToArray();
        running.Show();
        await running.Until(()=>Rows().Length==done.Length);
        Assert.Equal(done.Length,Rows().Length);
        if(ended>=0) {
            files[ended].Dispose();
            await running.Until(()=>Rows().Length==done.Length-1);
            Assert.Equal(done.Length-1,Rows().Length);
            Assert.DoesNotContain(files[ended].Sequence,Rows());
        }
        running.Home.UpdateActivity();
        return running.Words();
    }

    /// <summary>An upload counts the files whose bytes are not all read yet; when all are read, the number of the status stands until they are saved.</summary>
    [Theory, InlineData(4,"4 files",new long[]{0,0,0,0}), InlineData(4,"4 files",new long[]{512,0,0,0}), InlineData(2,"3 files",new long[]{512,512,512}),
     InlineData(4,"1 file",new long[]{1024,1024,1024,512}), InlineData(5,"2 files",new long[]{1024,1024,1024,512,512}), InlineData(4,"4 files",new long[]{1024,1024,1024,1024})]
    public async Task An_upload_counts_the_files_that_are_not_read_whole(int told,string expected,long[] done) =>
        Assert.Equal("Pair A: Uploading "+expected,await UploadSays(told,-1,done));

    /// <summary>A file of an upload that ends lowers the number of files the card shows.</summary>
    [Fact]
    public async Task A_file_of_an_upload_that_ends_lowers_the_number() =>
        Assert.Equal("Pair A: Uploading 3 files",await UploadSays(4,3,512,512,512,512));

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

    /// <summary>All pairs lists the pairs at work first, then the paused, the held and the failed ones, and no pair at rest.</summary>
    [Fact]
    public void All_lists_working_then_paused_held_and_failed_pairs() {
        var end=DateTime.Today.AddDays(2).AddHours(9);
        var today=DateTime.Today.AddHours(23);
        PairInfo Pair(string name)=>TestSupport.TestHost.Pair(name,name,@"C:\"+name,"/"+name,"account") with {CurrentLog="log",Notices=0};
        PairInfo Paused(string name,DateTime? until) {
            var pair=Pair(name);
            return pair with {Running=false,Definition=pair.Definition with {Rules=pair.Definition.Rules with {Paused=true,ResumeAt=until}}};
        }
        var pairs=new[]{
            Pair("Failed") with {Running=false,ProblemText="Folder missing"},
            Pair("Held") with {Running=false,HoldReason="Waiting for the network"},
            Pair("Rest") with {Activity=new(K.Idle)},
            Paused("Full",DateTime.Today) with {Phase=nameof(PairPhase.DiskFull)}, Paused("Paused",null), Paused("Today",today), Paused("Later",end),
            Pair("Waiting") with {Activity=new(K.WaitForRetry,WaitReason:"Unreadable")},
            Pair("Working") with {Activity=new(K.ReadFile,ReadPath:"One.txt")} };
        var host=new TestSupport.StatusPairsHost(new(pairs));
        host.Set(pairs);
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),pairs),false);
        home.ShowActivity(true);
        Assert.Equal(new[]{
            ("Waiting","Waiting to retry","Unreadable"), ("Working","Reading 1 file",null),
            ("Paused","Paused",null), ("Today",$"Paused, until {today.ToShortTimeString()}",null), ("Later",$"Paused, until {end.ToShortDateString()} {end.ToShortTimeString()}",null),
            ("Held","Waiting for the network",null), ("Failed","Needs attention","Folder missing"), ("Full","Waiting for disk space",null) },
            home.Operations.Select(o=>(o.Key,o.Value.Headline,o.Value.Reason)));
        home.SelectedPairId="Later";
        Assert.Equal($"Paused, until {end.ToShortDateString()} {end.ToShortTimeString()}",home.PairState);
        Assert.Empty(home.Operations);
        var until=home.PairState;
        host.Set(pairs.Select(p=>p with {Notices=2}).ToArray());
        home.Refresh();
        Assert.Equal("Notices; "+until,home.PairState);
        home.SelectedPairId="Paused";
        Assert.Equal("Notices",home.PairState);
        home.ShowActivity(false);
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
