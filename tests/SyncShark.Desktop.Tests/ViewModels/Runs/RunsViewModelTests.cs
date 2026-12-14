using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

public sealed class RunsViewModelTests
{
    [Fact]
    public void Home_category_alone_activates_the_indicator_and_clearing_it_notifies()
    {
        var host=TestHost.CreateHost();
        using var vm=new RunsViewModel(host,new SynchronousDispatcher(),host);
        var changes=new List<bool>();
        vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(vm.FilterActive)) changes.Add(vm.FilterActive);};
        vm.SetHomeFilters(vm.Show,vm.Period,RunHistory.Move);
        vm.SetHomeFilters(vm.Show,vm.Period,null);
        Assert.Equal(new[]{true,false},changes);
    }

    [Theory]
    [InlineData("MoveRemote", "old folder", "new folder", "Rename synced to Dropbox")]
    [InlineData("RenameCaseLocal", "Folder/file", "folder/FILE", "Rename synced to PC")]
    [InlineData("MoveLocal", "a/file", "other/nested/new", "Move synced to PC")]
    [InlineData("MoveRemote", "a/file", "file", "Move synced to Dropbox")]
    [InlineData("RenameCaseRemote", "", "legacy", "Rename synced to Dropbox")]
    [InlineData("Upload", "", "Reports/example.txt", "Uploaded to Dropbox")]
    public async Task Destination_search_shows_recorded_action(string op,string oldPath,string path,string action)
    {
        var host=TestHost.CreateHost(); var entry=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,op,path,oldPath,op.EndsWith("Local")?"Local":"Remote"));
        var proxy=new TestHostProxy(host){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([entry],1,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search=path};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.NotEmpty(vm.Runs); Assert.All(vm.Runs,row=>{
            Assert.Equal(action,RunEventText.ActionText(row.Line.Event,DesktopText.Device,DesktopText.Bin)); Assert.Equal(action,row.Subtitle);
            if(oldPath.Length!=0) Assert.Contains(row.DetailFields,f=>f.Label=="Previous Path" && f.Value==oldPath);
        });
    }

    [Fact]
    public void Pair_failure_shows_the_action_without_the_containing_directory()
    {
        var row = new RunLineRowViewModel(new(1,"pair","log",null,new(RunEventKind.Failed,"PairLoop","/Projects/Pair","","Permanent")),new("pair","Pair A",false));
        Assert.Equal("Could not sync item", row.Subtitle);
    }

    [Theory]
    [InlineData("ReconcilePin", false)]
    [InlineData("MarkAgreedRoot", false)]
    [InlineData("Fetch", true)]
    public void File_changes_omits_only_metadata_failures(string operation, bool fileChange)
    {
        var projection = new ActivityHistory<RunLineRowViewModel>(true);
        var line = new RunLine(1,"pair","log",null,new(RunEventKind.Effect,operation,"a","","Failed"));
        Assert.Equal(fileChange, projection.Project(line, "FileChanges", Row, [], r => r.Line, out _) != null);
        Assert.NotNull(projection.Project(line, "AllActivity", Row, [], r => r.Line, out _));
    }

    [Theory]
    [InlineData("Upload", 0L, "0 B")]
    [InlineData("Download", 1200L, "1.2 KB")]
    [InlineData("MoveLocal", null, null)]
    [InlineData("DeleteRemote", 1000L, "1 KB")]
    [InlineData("CreateRemoteFolder", 0L, null)]
    public void Size_uses_only_recorded_file_bytes(string what, long? bytes, string? expected)
    {
        var row = new RunLineRowViewModel(new(1,"pair","log",null,new RunEvent(RunEventKind.Effect,what,"a","","Remote") {Size=bytes}), new("pair","Pair A",false));
        Assert.Equal(expected, row.SizeText);
        Assert.Equal(expected, row.DetailFields.SingleOrDefault(f => f.Label == "Size")?.Value);
    }

    /// <summary>A search reports no match only after the live head settles, not while rows may still arrive.</summary>
    [Fact]
    public async Task Search_waits_for_a_settled_head_before_publishing_no_match()
    {
        var host=TestHost.CreateHost(); var release=new TaskCompletionSource<ApiResult>();
        var line=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"),1);
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>q.Older?.Before==null ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([],2,null,End:2,Older:new(1)))) : release.Task};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host);
        var load=vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        try { Assert.False(load.IsCompleted); Assert.Equal(DesktopText.Get("ActivityReading"),vm.RunsEmptyState); }
        finally { release.SetResult(new(ApiResult.Ok,new LinePage([line],2,null,End:2,Older:new()))); await load; }
        Assert.NotEmpty(vm.Runs);Assert.Null(vm.RunsEmptyState);
    }

    [Fact]
    public async Task Current_log_append_after_the_snapshot_updates_Activity_without_another_history_read()
    {
        var host=TestHost.CreateHost(); var status=await TestHost.ReadStatusAsync(host);
        var pair=TestHost.Pair(status,TestHost.DesignPairId);
        var log=await TestHost.DesignAutoSyncLogAsync(host);
        var proxy=new TestHostProxy(host);
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host);
        await vm.ApplyPairsAsync([pair with {CurrentLog=log}],true);
        var reads=proxy.HistoryReads;
        Assert.False(vm.Snapshot);Assert.Null(vm.RunsEmptyState);
        var line=host.EmitLiveLine(log,"append",isPerFile:true);
        Assert.Contains(vm.Runs,r=>r.Line==line);Assert.Equal(reads,proxy.HistoryReads);
        await vm.ApplyPairsAsync([pair with {CurrentLog=null}],true);
        Assert.True(vm.Snapshot);
        var stale=host.EmitLiveLine(log,"stale",isPerFile:true);
        Assert.DoesNotContain(vm.Runs,r=>r.Line==stale);
    }

    [Theory]
    [InlineData(RunHistory.AutoSync)]
    [InlineData(RunHistory.Repair)]
    public async Task End_inside_period_supplies_start_and_scopes_events_across_midnight(string kind)
    {
        var host=TestHost.CreateHost();DateTimeOffset midnight=DateTime.Today;
        var run=new RunHistory(kind,global::SyncShark.Core.Contracts.LogLine.Requested,midnight.AddMinutes(-2),RunHistory.Running);
        LogLineInfo Effect(DateTimeOffset time,string path)=>new(time,new(RunEventKind.Effect,"Upload",path,"","Remote"));
        LogLineInfo[] lines=[Effect(run.Start.AddTicks(-1),"before"),new(run.Start,RunEvent.Parse(run.Line())),Effect(midnight.AddMinutes(-1),"inside"),
            new(midnight,RunEvent.Parse((run with {Outcome=RunHistory.Completed,Uploads=1}).Line())),Effect(midnight.AddTicks(1),"after")];
        var positioned = lines.Select((line, i) => line with { RecordStart = i, RecordEnd = i + 1 }).ToArray();
        var proxy = new TestHostProxy(host) { ReadPageHook = (q, _) => {
            long end = q.End ?? positioned.Length;
            var items = positioned.Where(l => l.RecordEnd <= end && (RunHistory.Read(l.Event) != null || !(l.At < q.Since || l.At >= q.Until)));
            return Task.FromResult(new ApiResult(ApiResult.Ok, new LinePage(items.Reverse().ToArray(), end, null, run.Start, end, new())));
        } };
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Show="Runs"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.True(vm.HasOlder);var row=vm.Runs.First();Assert.Equal(run.Start,row.Run!.Start);
        Assert.Equal(new[]{"Pair","ActivityKind","RunTrigger","RunStarted","RunEnded","ActivityOutcome","RunTotals"}.Select(DesktopText.Get),row.DetailFields.Select(f=>f.Label));
        Assert.Equal(DesktopText.Get(kind==RunHistory.AutoSync?"RunKindAutoSync":"RunKindRepair"),row.Title);
        Assert.Contains(DesktopText.Get("RunOutcomeCompleted"),row.Subtitle);
        Assert.Contains("Uploads: 1",row.Subtitle);await row.ShowEvents!.ExecuteAsync();
        Assert.Equal("inside",Assert.Single(vm.Runs).Title);Assert.Equal(row.Line.Log,vm.Runs[0].Line.Log);Assert.Equal(row.Line.Pair,vm.Runs[0].Line.Pair);
    }

    [Theory]
    [InlineData("Today",1)]
    [InlineData("SevenDays",7)]
    [InlineData("ThirtyDays",30)]
    public async Task Home_counts_the_whole_period_even_with_no_preview_rows(string period,int days)
    {
        var host=TestHost.CreateHost();var since=DateTime.Today.AddDays(1-days).ToUniversalTime();
        var until=DateTime.Today.AddDays(1).ToUniversalTime();var seen=new List<RunLines>();
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>{
            seen.Add(q);var row=new LogLineInfo(since,new(RunEventKind.Effect,"Upload","sample","","ok"));
            return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(row,101).ToArray(),101,null)));
        }};
        var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{},reader:proxy);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.Progress) && home.Progress==string.Empty)done.TrySetResult();};
        home.Period=period; home.ShowActivity(true);
        await done.Task;Assert.NotEmpty(seen);Assert.All(seen,q=>{Assert.Equal(since,q.Since);Assert.Equal(until,q.Until);});
        Assert.Equal(string.Empty,home.Progress);Assert.Empty(home.Recent);Assert.Equal(101L*seen.Count,home.Counts[0].Count);
    }

    [Fact]
    public async Task Home_filters_arrive_together_and_start_no_read_of_their_own()
    {
        var host=TestHost.CreateHost();var lists=0;
        var proxy=new TestHostProxy(host){ListLogsHook=(q,ct)=>{lists++;return host.ListLogsAsync(q,ct);}};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search="old"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        var before=lists;
        vm.SetHomeFilters("Runs","SevenDays",RunHistory.Move);
        Assert.Equal(before,lists);Assert.False(vm.Reading);
        Assert.Equal(("Runs","SevenDays","",RunHistory.Move),(vm.Show,vm.Period,vm.Search,vm.OperationCategory));
    }

    [Fact]
    public async Task Home_stops_on_a_log_listing_that_does_not_advance_and_reports_partial()
    {
        var host=TestHost.CreateHost();var lists=0;
        var proxy=new TestHostProxy(host){ListLogsHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([],++lists<5 ? "same" : null)))};
        var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{},reader:proxy);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.Progress) && home.Progress!=DesktopText.Get("HomeCounting"))done.TrySetResult();};
        home.ShowActivity(true);await done.Task;
        Assert.Equal(DesktopText.Get("HomePartial"),home.Progress);Assert.Equal(2,lists);
    }

    [Fact]
    public async Task Activity_and_tray_find_the_same_rows_for_one_search()
    {
        var host=TestHost.CreateHost();
        var now=DateTimeOffset.Now;var repair=new RunHistory(RunHistory.Repair,global::SyncShark.Core.Contracts.LogLine.Requested,now.AddMinutes(-1),RunHistory.Running);
        var paused=new RunHistory(RunHistory.AutoSync,global::SyncShark.Core.Contracts.LogLine.Automatic,now.AddMinutes(-2),RunHistory.Running);
        var proxy=new TestHostProxy(host){ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,
            new LinePage([new(repair.Start,RunEvent.Parse(repair.Line())),new(now,new(RunEventKind.Effect,"Upload","Reports/sample.txt","","Remote")),
                new(now,RunEvent.Parse((repair with {Outcome=RunHistory.Completed,Uploads=1}).Line())),
                new(paused.Start,RunEvent.Parse(paused.Line())),new(now,RunEvent.Parse((paused with {Outcome=RunHistory.Paused}).Line()))],5,null)))};
        var status=await TestHost.ReadStatusAsync(host);
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Show="AllActivity"};
        using var tray=new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(proxy,new SynchronousDispatcher(),host.Commands,()=>{},()=>{},_ => Task.CompletedTask,()=>{}){Show="AllActivity"};
        await vm.ApplyPairsAsync(status.Pairs,true,requestedPair:TestHost.DesignPairId);
        tray.ApplyStatus(status,false,true);tray.SelectedPair=tray.PairOptions.Single(p=>p.PairId==TestHost.DesignPairId);tray.SetFeedOpen(true);
        var shown=vm.Runs.First(r=>r.Run==null).Subtitle;var run=vm.Runs.First(r=>r.Run?.Kind==RunHistory.Repair);
        // A phrase can span the shown title and outcome of a run, as "Repair Completed" does.
        // A run stopped by Pause shows other words, yet its recorded outcome still finds it.
        foreach(var search in new[]{shown,nameof(RunEventKind.Effect),"Remote",run.Title+" "+run.Subtitle.Split(':')[0],RunHistory.Paused,"missing"})
        {
            vm.Search=search;tray.Search=search;await vm.Retry.ExecuteAsync();
            Assert.Equal(vm.Runs.Count,tray.Activity.Cast<object>().Count());
            Assert.Equal(search!="missing",vm.Runs.Count!=0);
        }
    }

    [Fact]
    public async Task Older_requests_the_previous_recorded_day_with_the_search_still_applied()
    {
        var host=TestHost.CreateHost();DateTimeOffset old=DateTime.Today.AddDays(-5);
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,q.Since>old
            ? new LinePage([],1,null,old) : new LinePage([new(old,new(RunEventKind.Effect,"Upload","needle","","ok")),new(old,new(RunEventKind.Effect,"Upload","other","","ok"))],2,null)))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search="needle"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.True(vm.HasOlder);Assert.Empty(vm.Runs);await vm.Older.ExecuteAsync();
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>Assert.Equal("needle",row.Title));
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
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,q.Older?.Before==null?new LinePage([],40,null,End:40,Older:new(17)):new LinePage([new(at,new(RunEventKind.Effect,"Upload","sample.txt","denied","Failed"),17)],40,null,End:40,Older:new())))};
        using var vm=new RunsViewModel(proxy,new SynchronousDispatcher(),host){Search="denied"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>{Assert.Equal("sample.txt",row.Title);Assert.Equal("Could not sync item",row.Subtitle);Assert.Equal(at.LocalDateTime.ToString("G"),row.ExactTime);Assert.Equal("denied",row.DetailText);Assert.False(row.IsCompletedEffect);Assert.Equal(at,row.Line.At);Assert.Contains(row.DetailFields,f=>f.Label==DesktopText.Get("ActivitySequence") && f.Value==row.Line.Sequence.ToString());Assert.Equal(TestHost.DesignPairId,row.Line.Pair);});
    }
    [Theory]
    [InlineData(false,RunHistory.Unexpected)]
    [InlineData(true,RunHistory.Running)]
    public void Unpaired_start_uses_log_liveness_and_end_replaces_only_its_kind(bool current,string outcome)
    {
        var at=DateTimeOffset.Now;var projection=new ActivityHistory<RunLineRowViewModel>(current);
        var run=new RunHistory(RunHistory.AutoSync,global::SyncShark.Core.Contracts.LogLine.Automatic,at,RunHistory.Running);
        var rows=new List<RunLineRowViewModel>();
        void Add(RunHistory boundary){var row=projection.Project(new(rows.Count,"p","log",at,RunEvent.Parse(boundary.Line())),"Runs",Row,rows,r=>r.Line,out _);rows.Add(row!);}
        Add(run);Add(run with {Kind=RunHistory.Repair});Assert.All(rows,r=>{ Assert.Equal(outcome,r.Run!.Outcome); Assert.Contains(DesktopText.Get(current?"RunOutcomeRunning":"RunUnexpected"),r.Subtitle); });
        Add(run with {Kind=RunHistory.Repair,Outcome=RunHistory.Completed});Assert.Equal(2,rows.Count);Assert.Equal(RunHistory.Completed,rows[1].Run!.Outcome);
        Assert.Equal(current,run.InWindow(at,at.AddDays(1),at.AddDays(2),current));
        Assert.True((run with {Outcome=RunHistory.Completed}).InWindow(at.AddDays(2),at.AddDays(1),at.AddDays(2),false));
        Assert.Null(projection.Project(new(1,"stage"),"AllActivity",Row,[],r=>r.Line,out _));
    }

    private static RunLineRowViewModel Row(RunLine line, RunHistory? run) => new(line, new("p", "Pair A", false), run);
}
