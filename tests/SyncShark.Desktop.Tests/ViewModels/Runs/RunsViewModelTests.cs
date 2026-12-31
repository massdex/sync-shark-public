using SyncShark.Cli.Shared;
using System.Text.Json;
using TextKey = SyncShark.Core.Contracts.TextKey;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

public sealed class RunsViewModelTests
{
    [Fact]
    public void Home_category_alone_activates_the_indicator_and_clearing_it_notifies()
    {
        var host=TestHost.CreateHost();
        using var vm=new RunsViewModel(new SynchronousDispatcher(),host, new RecordingExternalActions());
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
        var proxy=new TestHostProxy(host){ActivityRequestHook=(q,_)=>Page(q, [entry])};
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions()){Search=path};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.NotEmpty(vm.Runs); Assert.All(vm.Runs,row=>{
            Assert.Equal(action,RunEventText.ActionText(row.Line.Event,DesktopText.Device,DesktopText.Bin)); Assert.Equal(action,row.Subtitle);
            if(oldPath.Length!=0) Assert.Contains(row.DetailFields,f=>f.Label=="Previous Path" && f.Value==oldPath);
        });
    }

    [Fact]
    public void Pair_failure_shows_the_action_without_the_containing_directory()
    {
        var row = new RunLineRowViewModel(new(1,"pair","log",null,new(RunEventKind.Failed,"PairLoop","/Projects/Pair","","Permanent")),new("pair","Pair A"));
        Assert.Equal("Could not sync", row.Subtitle);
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
        var row = new RunLineRowViewModel(new(1,"pair","log",null,new RunEvent(RunEventKind.Effect,what,"a","","Remote") {Size=bytes}), new("pair","Pair A"));
        Assert.Equal(expected, row.SizeText);
        Assert.Equal(expected, row.DetailFields.SingleOrDefault(f => f.Label == "Size")?.Value);
    }

    /// <summary>A failure no caller foresaw still ends the read, so Retry can read again.</summary>
    [Fact]
    public async Task An_unforeseen_read_failure_ends_the_read_and_leaves_Retry_usable()
    {
        var host=TestHost.CreateHost();
        var proxy=new TestHostProxy(host){ActivityRequestHook=(_,_)=>throw new UnauthorizedAccessException("pipe refused")};
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions());
        await vm.ApplyPairsAsync(host.Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.False(vm.Reading);Assert.NotNull(vm.ReadError);Assert.True(vm.Retry.CanExecute(null));
        proxy.ActivityRequestHook=null;await vm.Retry.ExecuteAsync();
        Assert.Null(vm.ReadError);Assert.NotEmpty(vm.Runs);
    }

    /// <summary>The details use the filter's and the row's words, never the recorded code words.</summary>
    [Theory, InlineData("DeleteLocal","Local","Deletions"), InlineData("Upload","Failed","Upload"), InlineData("MoveRemote","Remote","Move"),
     InlineData("MoveRemote","Failed","Move","denied"), InlineData("MoveRemote","Remote","Rename","b.txt"), InlineData("RenameCaseLocal","Failed","Rename","denied"),
     InlineData("Keep","Local","Keep on This PC")]
    public void Details_name_the_operation_and_outcome_in_words(string op,string outcome,string operation,string detail="")
    {
        var row=new RunLineRowViewModel(new(1,"pair","log",null,new(RunEventKind.Effect,op,"a.txt",detail,outcome)),new("pair","Pair A"));
        Assert.Equal(operation,row.DetailFields.Single(f=>f.Label==ClientText.Get(ClientKey.ActivityOperation)).Value);
        Assert.Equal(row.Subtitle,row.DetailFields.Single(f=>f.Label==ClientText.Get(ClientKey.ActivityOutcome)).Value);
        Assert.DoesNotContain(row.DetailFields,f=>f.Value is "DeleteLocal" or "MoveRemote" or "Effect" or "Local" or "Remote");
    }

    /// <summary>The page takes the day from its clock, so the first status read after midnight opens the new day.</summary>
    [Fact]
    public async Task The_first_status_read_after_midnight_opens_the_new_day()
    {
        var host=TestHost.CreateHost();var proxy=new TestHostProxy(host);var midnight=DateTime.Today.AddDays(1);
        var clock=new Tray.TrayViewModelTests.StepClock(new DateTimeOffset(midnight.AddMinutes(-1)));
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions()){Clock=clock};
        await vm.ApplyPairsAsync(host.Pairs,true);await vm.ApplyPairsAsync(host.Pairs,true);
        Assert.Equal(midnight.AddDays(-1),Assert.Single(proxy.ActivityCalls).Query.Since);
        clock.Now=new DateTimeOffset(midnight.AddMinutes(1));await vm.ApplyPairsAsync(host.Pairs,true);
        Assert.Equal(midnight,proxy.ActivityCalls[^1].Query.Since);Assert.Equal(2,proxy.ActivityCalls.Count);
    }

    /// <summary>A search reports no match only after the live head settles, not while rows may still arrive.</summary>
    [Fact]
    public async Task Search_waits_for_a_settled_head_before_publishing_no_match()
    {
        var host=TestHost.CreateHost(); var release=new TaskCompletionSource<ApiResult>();
        var line=new LogLineInfo(DateTimeOffset.Now,new(RunEventKind.Effect,"Upload","sample","","ok"),1);
        var proxy = new TestHostProxy(host) { ActivityRequestHook = async (q, _) => {
            await release.Task;
            return await Page(q, [line]);
        }, WatchHook = Quiet };
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions());
        var load=vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        try { Assert.False(load.IsCompleted); Assert.Equal(ClientText.Get(ClientKey.ActivityReading),vm.RunsEmptyState); }
        finally { release.SetResult(ApiResult.Success); await load; }
        Assert.NotEmpty(vm.Runs);Assert.Null(vm.RunsEmptyState);
    }

    [Fact]
    public async Task Current_log_append_after_the_snapshot_updates_Activity_without_another_history_read()
    {
        var host=TestHost.CreateHost(); var status=await TestHost.ReadStatusAsync(host);
        var pair=TestHost.Pair(status,TestHost.DesignPairId);
        var log=await TestHost.DesignAutoSyncLogAsync(host);
        var proxy=new TestHostProxy(host);
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions());
        await vm.ApplyPairsAsync([pair with {CurrentLog=log}],true, requestedPair: pair.Definition.Id);
        var reads=proxy.HistoryReads;
        Assert.False(vm.Snapshot);Assert.Null(vm.RunsEmptyState);
        var line=host.EmitLiveLine(log,"append",isPerFile:true);
        Assert.Contains(vm.Runs,r=>r.Line==line);Assert.Equal(reads,proxy.HistoryReads);
        Assert.Equal(new[] { ActivityRead.Open, ActivityRead.Newer }, proxy.ActivityCalls.Select(q => q.Action));
        Assert.Equal(line.RecordEnd, proxy.ActivityCalls.Last().Growth!.End);
        host.RetireLog(log);
        await vm.ApplyPairsAsync([pair with {CurrentLog=null}],true);
        Assert.True(vm.Snapshot);
        var stale=host.EmitLiveLine(log,"stale",isPerFile:true);
        Assert.DoesNotContain(vm.Runs,r=>r.Line==stale);
    }

    /// <summary>A failed reading of the working files is no longer told after a return to the page and a good reading with the same rows.</summary>
    [Fact]
    public async Task A_return_to_the_page_cures_a_failed_reading_although_no_row_changes()
    {
        var (host, run, pair) = WorkingFilesPage();
        Works(run, "Folder/1.txt");
        using var vm = new RunsViewModel(new SynchronousDispatcher(), host, new RecordingExternalActions());
        await vm.ApplyPairsAsync([pair], true);
        var rows = vm.Runs.Select(row => row.Line).ToArray();
        Assert.Contains(rows, line => line.IsWorking);
        void Return()
        {
            vm.SetVisible(false);
            vm.SetVisible(true);
        }
        host.Unread = true;
        Return();
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), vm.ReadError);
        host.Unread = false;
        Return();
        Assert.Null(vm.ReadError);
        Assert.Equal(rows, vm.Runs.Select(row => row.Line));
    }

    /// <summary>A failed reading of the working files is no longer told once the pair rests, although no row changes.</summary>
    [Fact]
    public async Task The_rest_of_the_pair_cures_a_failed_reading_although_no_row_changes()
    {
        var (host, _, pair) = WorkingFilesPage();
        host.Unread = true;
        using var vm = new RunsViewModel(new SynchronousDispatcher(), host, new RecordingExternalActions());
        await vm.ApplyPairsAsync([pair], true);
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), vm.ReadError);
        var rows = vm.Runs.Select(row => row.Line).ToArray();
        Assert.NotEmpty(rows);
        await vm.ApplyPairsAsync([pair with { Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.Idle) }], true);
        Assert.Null(vm.ReadError);
        Assert.Equal(rows, vm.Runs.Select(row => row.Line));
    }

    /// <summary>A log that could not be read keeps its warning and its Retry beside a good reading of the working files.</summary>
    [Fact]
    public async Task A_good_reading_of_the_working_files_keeps_the_warning_of_a_failed_log()
    {
        var (host, run, pair) = WorkingFilesPage();
        host.Refused = true;
        using var vm = new RunsViewModel(new SynchronousDispatcher(), host, new RecordingExternalActions());
        await vm.ApplyPairsAsync([pair], true);
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), vm.ReadError);
        Works(run, "Folder/1.txt");
        vm.SetVisible(false);
        vm.SetVisible(true);
        Assert.Contains(vm.Runs, row => row.Line.IsWorking);
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), vm.ReadError);
        Assert.True(vm.Retry.CanExecute(null));
    }

    // One pair at work with one recorded row, on a host whose readings a case can fail.
    private static (WorkingFilesHost Host, global::Massdex.SyncShark.Desktop.Host.Fake.FakeRunState Run, PairInfo Pair) WorkingFilesPage()
    {
        var state = new global::Massdex.SyncShark.Desktop.Host.Fake.FakeHostState();
        var host = global::Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Sample(state);
        state.Runs.Clear();
        state.Pairs.Clear();
        var run = new global::Massdex.SyncShark.Desktop.Host.Fake.FakeRunState("live", TestHost.DesignPairId, RunHistory.AutoSync, global::SyncShark.Core.Contracts.LogLine.Automatic, DateTimeOffset.UtcNow);
        state.Runs.Add(run.RunId, run);
        run.Append(new(RunEventKind.Effect, "Upload", "done.txt", "", "Remote"));
        var pair = TestHost.Pair(TestHost.DesignPairId, "Pair A", @"C:\Pair", "/Pair", "account") with {
            Running = true,
            CurrentLog = run.RunId,
            Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.Upload) };
        state.Pairs[pair.Definition.Id] = pair;
        return (new(host), run, pair);
    }

    private static void Works(global::Massdex.SyncShark.Desktop.Host.Fake.FakeRunState run, string path)
    {
        global::SyncShark.Core.Contracts.PairActivitySlot.Current.Value = run.Activity;
        new global::SyncShark.Core.Contracts.PairActivitySlot.WorkingFile().Start(global::SyncShark.Core.Contracts.Op.Upload, path, total: 1024);
    }

    private sealed class WorkingFilesHost(global::Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        internal bool Unread, Refused;

        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) =>
            Unread && input is ActivityRequest { Action: ActivityRead.Progress } || Refused && input is Watch
                ? Task.FromResult(new ApiResult(ApiResult.Unsupported))
                : Host.Call(method, input, ct);

        public override Task<ApiResult> StreamAsync<T>(string method, T input, Func<JsonElement, Task> output, CancellationToken ct) =>
            Host.StreamAsync(method, input, output, ct);
    }

    /// <summary>Closing the panel leaves the run selected without reopening it on a pair rename.</summary>
    [Fact]
    public async Task Dismissed_run_detail_stays_closed_when_events_render_again()
    {
        var host = TestHost.CreateHost();
        var pair = TestHost.Pair(await TestHost.ReadStatusAsync(host), TestHost.DesignPairId);
        using var vm = new RunsViewModel(new SynchronousDispatcher(), host, new RecordingExternalActions()) { Show = "Runs" };
        await vm.ApplyPairsAsync([pair], true, requestedPair: pair.Definition.Id);
        var run = vm.Runs.First(row => row.Run?.Kind == RunHistory.AutoSync);
        await run.ShowEvents!.ExecuteAsync();
        Assert.Same(run, vm.Detail);

        vm.Detail = null;
        var renamed = pair.Definition with { Name = "Renamed pair" };
        await vm.ApplyPairsAsync([pair with { Definition = renamed }], true);

        Assert.Equal(renamed.Name, vm.Runs.First().PairName);
        Assert.Null(vm.Detail);
        Assert.Contains(run.Line.Log!, vm.PeriodText);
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
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (q, _) => Page(q, lines) };
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions()){Show="Runs"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.True(vm.HasOlder);var row=vm.Runs.First();Assert.Equal(run.Start,row.Run!.Start);
        Assert.Equal(new[]{"Pair","ActivityKind","RunTrigger","RunStarted","RunEnded","ActivityOutcome","RunTotals"}.Select(ClientText.Get),row.DetailFields.Select(f=>f.Label));
        Assert.Equal(ClientText.Get(kind==RunHistory.AutoSync?ClientKey.RunKindAutoSync:ClientKey.RunKindRepair),row.Title);
        Assert.Equal(ClientText.Get(ClientKey.RunOutcomeCompleted),row.DetailFields.Single(f=>f.Label==ClientText.Get(ClientKey.ActivityOutcome)).Value);
        Assert.Equal("1 uploaded",row.Subtitle);await row.ShowEvents!.ExecuteAsync();
        Assert.Equal("inside",Assert.Single(vm.Runs).Title);Assert.Equal(row.Line.Log,vm.Runs[0].Line.Log);Assert.Equal(row.Line.Pair,vm.Runs[0].Line.Pair);
    }

    [Fact]
    public async Task Home_filters_arrive_together_and_start_no_read_of_their_own()
    {
        var host=TestHost.CreateHost();var lists=0;
        var proxy=new TestHostProxy(host){ListLogsHook=(q,ct)=>{lists++;return host.ListLogsAsync(q,ct);}};
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions()){Search="old"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        var before = proxy.ActivityCalls.Count;
        Assert.Equal(1, before);
        vm.SetHomeFilters("Runs","SevenDays",RunHistory.Move);
        Assert.Equal(before,proxy.ActivityCalls.Count);Assert.Equal(0,lists);Assert.False(vm.Reading);
        Assert.Equal(("Runs","SevenDays","",RunHistory.Move),(vm.Show,vm.Period,vm.Search,vm.OperationCategory));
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
        proxy.ActivityRequestHook = async (q, ct) => {
            var fixture = await proxy.ReadPageHook(new(TestHost.DesignPairId, "log"), ct);
            return await Page(q, ((LinePage)fixture.Value!).Items);
        };
        var status=await TestHost.ReadStatusAsync(host);
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions()){Show="AllActivity"};
        using var tray=new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(proxy,new SynchronousDispatcher(),proxy,()=>{},_ => Task.CompletedTask,()=>{}, new RecordingDialogService(), new RecordingExternalActions()){Show="AllActivity"};
        await vm.ApplyPairsAsync(status.Pairs,true,requestedPair:TestHost.DesignPairId);
        tray.ApplyStatus(status,false,true);tray.SelectedPair=tray.PairOptions.Single(p=>p.PairId==TestHost.DesignPairId);tray.SetFeedOpen(true);
        var shown=vm.Runs.First(r=>r.Run==null).Subtitle;var run=vm.Runs.First(r=>r.Run?.Kind==RunHistory.Repair);
        // A phrase can span the shown title and outcome of a run, as "Repair 1 uploaded" does.
        // A run stopped by Pause shows other words, yet its recorded outcome still finds it.
        foreach(var search in new[]{shown,nameof(RunEventKind.Effect),"Remote",run.Title+" "+run.Subtitle.Split(':')[0],RunHistory.Paused,"missing"})
        {
            vm.Search=search;tray.Search=search;await vm.Retry.ExecuteAsync();
            Assert.Equal(vm.Runs.Count,tray.Activity.Cast<object>().Count());
            Assert.Equal(search!="missing",vm.Runs.Count!=0);
        }
    }

    /// <summary>The earlier day, Latest, Retry and a run's events leave one line each; a read by the page leaves none.</summary>
    [Fact]
    public async Task A_press_that_reads_activity_leaves_one_line()
    {
        var host = TestHost.CreateHost(); DateTimeOffset old = DateTime.Today.AddDays(-5);
        var pairs = (await TestHost.ReadStatusAsync(host)).Pairs;
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (q, _) => Page(q, [new(old, new(RunEventKind.Effect, "Upload", "a", "", "ok"))]) };
        using var days = new RunsViewModel(new SynchronousDispatcher(), proxy, new RecordingExternalActions());
        days.SetVisible(false); // A shown page also follows its logs, and this host knows none of them.
        await FailureLog.Presses(() => days.ApplyPairsAsync(pairs, true, requestedPair: TestHost.DesignPairId));
        await FailureLog.Presses(() => days.Previous.ExecuteAsync(), nameof(days.Previous));
        await FailureLog.Presses(() => days.Reset.ExecuteAsync(), nameof(ClientKey.ActivityLatest));
        await FailureLog.Presses(() => days.Retry.ExecuteAsync(), nameof(ClientKey.Retry));
        using var runs = new RunsViewModel(new SynchronousDispatcher(), host, new RecordingExternalActions()) { Show = "Runs" };
        runs.SetVisible(false);
        await runs.ApplyPairsAsync(pairs, true, requestedPair: TestHost.DesignPairId);
        await FailureLog.Presses(() => runs.Runs.First(row => row.Run != null).ShowEvents!.ExecuteAsync(), nameof(ClientKey.RunEvents));
    }

    /// <summary>Previous keeps the search when it opens the last recorded day.</summary>
    [Fact]
    public async Task Previous_requests_the_previous_recorded_day_with_the_search_still_applied()
    {
        var host=TestHost.CreateHost();DateTimeOffset old=DateTime.Today.AddDays(-5);
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (q, _) => Page(q,
            [new(old,new(RunEventKind.Effect,"Upload","needle","","ok")), new(old,new(RunEventKind.Effect,"Upload","other","","ok"))]) };
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions()){Search="needle"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.True(vm.HasOlder);Assert.Empty(vm.Runs);await vm.Previous.ExecuteAsync();
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>Assert.Equal("needle",row.Title));
    }

    [Theory]
    [InlineData(ApiResult.Ok,"ActivityNoMatch")]
    [InlineData(ApiResult.Unreadable,"ActivityUnreadable")]
    public async Task Empty_and_unreadable_are_distinct(string status,string key)
    {
        var host=TestHost.CreateHost();var proxy=new TestHostProxy(host){ActivityRequestHook=(q,_)=>status == ApiResult.Ok ? Page(q, []) : Task.FromResult(new ApiResult(status)),WatchHook=Quiet};
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions());
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.Equal(ClientText.Get(key),vm.RunsEmptyState);
    }

    [Fact]
    public async Task Failed_effect_keeps_recorded_fields_and_search_reads_the_second_page()
    {
        var host=TestHost.CreateHost();var at=DateTimeOffset.Now;
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (q, _) => Page(q,
            [new(at,new(RunEventKind.Effect,"Upload","sample.txt","denied","Failed")),
             ..Enumerable.Repeat(new LogLineInfo(at,new(RunEventKind.Effect,"Upload","other","","Remote")), TestHost.PageSize)]) };
        using var vm=new RunsViewModel(new SynchronousDispatcher(),proxy, new RecordingExternalActions()){Search="denied"};
        await vm.ApplyPairsAsync((await TestHost.ReadStatusAsync(host)).Pairs,true,requestedPair:TestHost.DesignPairId);
        Assert.NotEmpty(vm.Runs);Assert.All(vm.Runs,row=>{Assert.Equal("sample.txt",row.Title);Assert.Equal("Could not sync",row.Subtitle);Assert.Equal(at.LocalDateTime.ToString("G"),row.ExactTime);Assert.Equal("denied",row.DetailText);Assert.False(row.IsCompletedEffect);Assert.Equal(at,row.Line.At);Assert.Contains(row.DetailFields,f=>f.Label==ClientText.Get(ClientKey.ActivitySequence) && f.Value==row.Line.Sequence.ToString());Assert.Equal(TestHost.DesignPairId,row.Line.Pair);});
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
        Add(run);Add(run with {Kind=RunHistory.Repair});Assert.All(rows,r=>{ Assert.Equal(outcome,r.Run!.Outcome); Assert.Equal(!current ? ClientText.Get(ClientKey.RunUnexpected) : r.Run.Kind==RunHistory.AutoSync ? ClientText.Format(ClientKey.RunWatchingSince,RunLineText.LocalTime(at)) : ClientText.Get(ClientKey.RunOutcomeRunning),r.Subtitle); });
        Add(run with {Kind=RunHistory.Repair,Outcome=RunHistory.Completed});Assert.Equal(2,rows.Count);Assert.Equal(RunHistory.Completed,rows[1].Run!.Outcome);
        Assert.Equal(current,run.InWindow(at,at.AddDays(1),at.AddDays(2),current));
        Assert.True((run with {Outcome=RunHistory.Completed}).InWindow(at.AddDays(2),at.AddDays(1),at.AddDays(2),false));
        Assert.Null(projection.Project(new(1,"stage"),"AllActivity",Row,[],r=>r.Line,out _));
    }

    private static RunLineRowViewModel Row(RunLine line, RunHistory? run) => new(line, new("p", "Pair A"), run);

    // The logs of these pages get no new lines.
    private static Task<ApiResult> Quiet(Watch watch, CancellationToken ct) => new TaskCompletionSource<ApiResult>().Task.WaitAsync(ct);

    internal static Task<ApiResult> Page(ActivityRequest request, IReadOnlyList<LogLineInfo> lines)
    {
        var state = new global::Massdex.SyncShark.Desktop.Host.Fake.FakeHostState();
        var commands = global::Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Sample(state);
        state.Runs.Clear();
        var start = lines.Count == 0 ? null : RunHistory.Read(lines[0].Event);
        var run = new global::Massdex.SyncShark.Desktop.Host.Fake.FakeRunState("log", TestHost.DesignPairId,
            start?.Kind ?? RunHistory.AutoSync, start?.Trigger ?? "trigger", start?.Start ?? DateTime.Today);
        foreach (var line in lines.Skip(start == null ? 0 : 1)) run.Append(line.Event, at: line.At);
        state.Runs.Add(run.RunId, run);
        return commands.Call(global::Massdex.SyncShark.Desktop.Host.HostMethods.For<ActivityRequest>(), request);
    }

    /// <summary>Displaced keys separate the live edge from the visible page, even through a burst and a failed peek.</summary>
    [Fact]
    public async Task Returning_to_newest_catches_up_one_detached_fixture_burst_once()
    {
        var host = TestHost.CreateHost(global::Massdex.SyncShark.Desktop.Host.Fake.FakeHostScenario.LiveAutoSyncAndRepair);
        // Before 09:00 the fixed 09:00 design sample sorts above the live rows.
        host.RemoveRun("run-design-autosync");
        var reader = new TestHostProxy(host);
        var pair = host.Pairs.Single(p => p.Definition.Id == TestHost.DesignPairId);
        var log = pair.CurrentLog!;
        var limit = TestHost.PageSize;
        var history = Enumerable.Range(0, limit + 3).Select(n => host.EmitLiveLine(log, $"item-{n}", true)).Reverse().ToList();
        using var vm = new RunsViewModel(new SynchronousDispatcher(), reader, new RecordingExternalActions());
        await vm.ApplyPairsAsync(host.Pairs, true, requestedPair: pair.Definition.Id);
        Assert.Equal(history.Take(limit), vm.Runs.Select(r => r.Line));
        history.Insert(0, host.EmitLiveLine(log, "first-live", true));
        Assert.Equal(history.Take(limit), vm.Runs.Select(r => r.Line));
        await vm.Scroll(ActivityRead.Older, 2);
        Assert.Equal(history.Skip(2).Take(limit), vm.Runs.Select(r => r.Line));
        Assert.True(vm.Snapshot);
        int detached = reader.ActivityCalls.Count;
        var burst = Enumerable.Range(0, limit + 1).Select(n => host.EmitLiveLine(log, $"burst-{n}", true)).Reverse().ToList();
        Assert.Equal(detached, reader.ActivityCalls.Count);
        Assert.Equal(history.Skip(2).Take(limit), vm.Runs.Select(r => r.Line));
        reader.ActivityRequestHook = (q, _) => {
            var key = Assert.Single(q.Prefix!);
            var failed = q.Positions!.Select(p => p.Log == log ? p with {
                Fault = ApiResult.Missing, FailedRead = new(p.Pair, log, key.RecordStart, true, key.RecordEnd)
            } : p);
            var partial = new ActivityPage([], q with { Positions = failed.ToArray(), Anchor = [], Prefix = null }, false);
            return Task.FromResult(new ApiResult(ApiResult.Partial, partial));
        };
        Assert.False(await vm.Scroll(ActivityRead.Newer, 1));
        var failed = reader.ActivityCalls.Last();
        Assert.Equal(history[1].RecordEnd, Assert.Single(failed.Prefix!).RecordEnd);
        Assert.NotNull(vm.ReadError);
        vm.SetVisible(false);
        vm.SetVisible(true);
        Assert.Same(failed, reader.ActivityCalls.Last());
        Assert.Equal(history.Skip(2).Take(limit), vm.Runs.Select(r => r.Line));
        reader.ActivityRequestHook = null;
        await vm.Retry.ExecuteAsync();
        Assert.Same(failed, reader.ActivityCalls.Last());
        Assert.Equal(history.Skip(1).Take(limit), vm.Runs.Select(r => r.Line));
        Assert.True(await vm.Scroll(ActivityRead.Newer, 1));
        Assert.False(vm.Snapshot);
        Assert.Equal(burst.Take(limit), vm.Runs.Select(r => r.Line));
        Assert.Equal(burst.First().RecordEnd, Assert.Single(reader.ActivityCalls.Skip(detached), q => q.Growth != null).Growth!.End);
        await vm.Scroll(ActivityRead.Older, limit);
        Assert.Equal(burst.Skip(limit).Concat(history).Take(limit), vm.Runs.Select(r => r.Line));
        Assert.Equal(0, reader.HistoryReads);
    }

    /// <summary>Paused, resumed and paused again while older rows are shown: the run in between is there on the return, or the page says that the logs could not be listed.</summary>
    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true)]
    public async Task Returning_to_newest_shows_the_run_that_came_and_went_meanwhile(bool between, bool listed)
    {
        var state = new global::Massdex.SyncShark.Desktop.Host.Fake.FakeHostState();
        var commands = new global::Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost(
            [TestHost.Pair("pair", "Pair A", @"C:\Pair", "/Pair", TestHost.WorkAccountId)], state);
        void Run(string log, int minute) => state.Runs[log] = new(log, "pair", RunHistory.AutoSync, global::SyncShark.Core.Contracts.LogLine.Automatic, DateTime.Today.AddMinutes(minute));
        void Upload(string log, string path) => state.Runs[log].Append(new(RunEventKind.Effect, "Upload", path, "", "Remote"));
        void Pause(string log, int minute)
        {
            state.Runs[log].End(RunHistory.Completed, DateTime.Today.AddMinutes(minute));
            state.Runs[log].Retired = true;
            state.RaiseWritten();
        }
        Run("first", 0);
        for (int i = 0; i <= TestHost.PageSize; i++) Upload("first", $"row-{i}");
        var proxy = new TestHostProxy(TestHost.CreateHost()) {
            WatchHook = (q, ct) => commands.Call(global::Massdex.SyncShark.Desktop.Host.HostMethods.HostWatch, q, ct),
            ActivityRequestHook = (q, ct) => listed || q is not { Action: ActivityRead.Newer, Growth: null }
                ? commands.Call(global::Massdex.SyncShark.Desktop.Host.HostMethods.For<ActivityRequest>(), q, ct)
                : ActivityReader.ReadPage(q, commands.Pairs.ToArray(), (_, _) => throw new System.IO.IOException(),
                    new global::Massdex.SyncShark.Desktop.Host.Fake.FakeRunService(state, new()).ReadPageAsync, TestHost.PageSize, "PC", "bin", _ => Task.CompletedTask, ct)
        };
        using var vm = new RunsViewModel(new SynchronousDispatcher(), proxy, new RecordingExternalActions());
        await vm.ApplyPairsAsync(commands.Pairs, true);
        var newest = vm.Runs.Select(r => r.Line.Event.Path).ToArray();
        Assert.True(await vm.Scroll(ActivityRead.Older, 1));
        Pause("first", 1);
        await vm.ApplyPairsAsync(commands.Pairs, true);
        if (between) {
            Run("between", 2);
            await vm.ApplyPairsAsync(commands.Pairs, true);
            Upload("between", "meanwhile");
            Pause("between", 3);
            await vm.ApplyPairsAsync(commands.Pairs, true);
        }
        Assert.True(await vm.Scroll(ActivityRead.Newer, 1));
        Assert.Equal(between && listed ? newest.SkipLast(1).Prepend("meanwhile") : newest, vm.Runs.Select(r => r.Line.Event.Path));
        Assert.Equal(listed, vm.ReadError == null);
        Assert.Single(proxy.ActivityCalls, q => q.Action == ActivityRead.Open);
        if (listed) return;
        await vm.Retry.ExecuteAsync();
        Assert.Null(vm.ReadError);
        Assert.Equal(newest.SkipLast(1).Prepend("meanwhile"), vm.Runs.Select(r => r.Line.Event.Path));
    }

    /// <summary>Only a proven prune resets a scroll; changing account with identical pair IDs also starts a new Open.</summary>
    [Fact]
    public async Task Missing_reopens_the_same_selection_but_transport_loss_repeats_the_exact_peek()
    {
        var host = TestHost.CreateHost();
        var log = await TestHost.DesignAutoSyncLogAsync(host);
        for (int i = 0; i < TestHost.PageSize; i++) host.EmitLiveLine(log, $"item-{i}", true);
        var proxy = new TestHostProxy(host);
        var account = TestHost.WorkAccountId;
        using var vm = new RunsViewModel(new SynchronousDispatcher(), proxy, new RecordingExternalActions()) { Account = () => account };
        await vm.ApplyPairsAsync(host.Pairs, true, requestedPair: TestHost.DesignPairId);
        await vm.Scroll(ActivityRead.Older, 2);
        var before = vm.Runs.ToArray();
        host.Commands.LoseNextReply = true;
        await vm.Scroll(ActivityRead.Newer, 1);
        Assert.Equal(before, vm.Runs);
        Assert.NotNull(vm.ReadError);
        await vm.Retry.ExecuteAsync();
        Assert.Same(proxy.ActivityCalls[^2], proxy.ActivityCalls[^1]);
        proxy.ActivityRequestHook = (q, ct) => q.Action == ActivityRead.Open
            ? host.Call(global::Massdex.SyncShark.Desktop.Host.HostMethods.For<ActivityRequest>(), q, ct)
            : Task.FromResult(new ApiResult(ApiResult.Missing));
        await vm.Scroll(ActivityRead.Newer, 1);
        Assert.Equal(proxy.ActivityCalls[0], proxy.ActivityCalls[^1]);
        var count = proxy.ActivityCalls.Count;
        await vm.Scroll(ActivityRead.Newer, 1);
        Assert.Equal(count, proxy.ActivityCalls.Count);
        account = string.Empty;
        await vm.ApplyPairsAsync(host.Pairs, true);
        Assert.Equal(ActivityRead.Open, proxy.ActivityCalls.Last().Action);
        Assert.Null(proxy.ActivityCalls.Last().Account);
    }

    /// <summary>Listing failure sticks to the selection even after healthy scrolling and a sidebar return.</summary>
    [Fact]
    public async Task Explicit_listing_retry_reopens_after_movement_without_losing_healthy_rows()
    {
        var host = TestHost.CreateHost();
        var log = await TestHost.DesignAutoSyncLogAsync(host);
        for (int i = 0; i < TestHost.PageSize; i++) host.EmitLiveLine(log, $"entry-{i}", true);
        var proxy = new TestHostProxy(host);
        proxy.ActivityRequestHook = async (q, ct) => {
            var result = await host.Call(global::Massdex.SyncShark.Desktop.Host.HostMethods.For<ActivityRequest>(), q, ct);
            return q.Action == ActivityRead.Open ? result with { Status = ApiResult.Partial, Reason = ApiResult.Unreadable } : result;
        };
        using var vm = new RunsViewModel(new SynchronousDispatcher(), proxy, new RecordingExternalActions());
        await vm.ApplyPairsAsync(host.Pairs, true);
        var open = Assert.Single(proxy.ActivityCalls);
        var first = vm.Runs.First().Line;
        Assert.NotNull(vm.ReadError);
        await vm.Scroll(ActivityRead.Older, 1);
        Assert.NotEqual(first, vm.Runs.First().Line);
        vm.SetVisible(false);
        vm.SetVisible(true);
        Assert.NotNull(vm.ReadError);
        Assert.Equal(2, proxy.ActivityCalls.Count);
        proxy.ActivityRequestHook = null;
        await vm.Retry.ExecuteAsync();
        Assert.Same(open, proxy.ActivityCalls.Last());
        Assert.Null(vm.ReadError);
        Assert.Equal(first, vm.Runs.First().Line);
    }

    /// <summary>An existing source fault cannot veto movement through healthy logs or hijack Retry.</summary>
    [Fact]
    public async Task Open_with_a_faulted_source_then_scroll_healthy_history_and_retry_only_the_fault()
    {
        var state = new global::Massdex.SyncShark.Desktop.Host.Fake.FakeHostState();
        var commands = global::Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Sample(state);
        var denied = state.Runs["run-design-repair"];
        denied.LinesRefusalText = "Unavailable";
        var log = state.Runs["run-design-autosync"];
        for (int i = 0; i <= TestHost.PageSize; i++)
            log.Append(new(RunEventKind.Effect, "Upload", $"row-{i}", "", "Remote"));
        var proxy = new TestHostProxy(TestHost.CreateHost()) {
            ActivityRequestHook = (q, ct) => commands.Call(global::Massdex.SyncShark.Desktop.Host.HostMethods.For<ActivityRequest>(), q, ct)
        };
        using var vm = new RunsViewModel(new SynchronousDispatcher(), proxy, new RecordingExternalActions());
        await vm.ApplyPairsAsync(commands.Pairs, true, requestedPair: log.PairId);
        Assert.NotNull(vm.ReadError);
        var newest = vm.Runs.Select(r => r.Line).ToArray();
        Assert.Equal(TestHost.PageSize, newest.Length);
        Assert.True(await vm.Scroll(ActivityRead.Older, 1));
        Assert.Equal(newest.Skip(1), vm.Runs.SkipLast(1).Select(r => r.Line));
        Assert.NotNull(vm.ReadError);
        Assert.True(await vm.Scroll(ActivityRead.Newer, 1));
        Assert.Equal(newest, vm.Runs.Select(r => r.Line));
        Assert.NotNull(vm.ReadError);
        denied.LinesRefusalText = null;
        await vm.Retry.ExecuteAsync();
        Assert.Equal(ActivityRead.Retry, proxy.ActivityCalls.Last().Action);
        Assert.Null(vm.ReadError);
        Assert.Equal(newest, vm.Runs.Select(r => r.Line));
    }

    private static async Task<RunsViewModel> OpenLaptop(DeviceHost host, bool answered = true, IUiDispatcher? dispatcher = null)
    {
        var vm = new RunsViewModel(dispatcher ?? new SynchronousDispatcher(), host, new RecordingExternalActions()) { Account = () => DeviceHost.Account };
        await vm.ApplyPairsAsync(host.Pairs, true);
        vm.Devices.IsOpen = true;
        int local = host.LocalCalls;
        vm.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
        if (answered) await host.Arrive(DeviceHost.Laptop);
        Assert.Equal(local, host.LocalCalls);
        return vm;
    }
    private static string[] Titles(RunsViewModel vm) => vm.Runs.Select(r => r.Title).ToArray();

    /// <summary>A device with something unsent: what it sent before shows at once, then the rest, then each change as it arrives; it is asked once.</summary>
    [Fact]
    public async Task Another_device_shows_what_it_sent_then_the_rest_and_then_each_change()
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host, answered: false);
        Assert.Equal(["Report.txt"], Titles(vm));
        Assert.Null(vm.ReadError);
        Assert.True(vm.Devices.Loading);
        foreach (var name in new[] { "Budget.xlsx", "Photo.jpg" }) {
            host.Append(name);
            await host.Arrive(DeviceHost.Laptop);
            Assert.Equal(name, Titles(vm)[0]);
            Assert.Null(vm.ReadError);
        }
        Assert.Equal(3, vm.Runs.Count);
        var follow = Assert.Single(host.Follows);
        Assert.Equal((DeviceHost.Account, DeviceHost.LaptopId, DateTime.Today, true, false), (follow.Account, follow.Device, follow.Since, follow.Ask, follow.Once));
        Assert.All(host.Reads, q => Assert.Equal(DeviceHost.LaptopId, q.Device));
    }

    /// <summary>What tells only of a wait reads nothing again and asks nothing; no empty words come before everything was read, nor does the wait take away what is wrong.</summary>
    [Fact]
    public async Task A_wait_for_Dropbox_is_told_without_a_new_read()
    {
        var busy = ClientText.Format(ClientKey.DeviceWait, DeviceHost.Laptop.Name);
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host, answered: false);
        vm.Search = "nothing has this name";
        await host.Tell(true);
        int reads = host.Reads.Count;
        Assert.True(vm.RowsExpected);
        Assert.Equal(string.Empty, vm.EmptyText);
        await host.Tell(true, retryAt: DateTimeOffset.UtcNow.AddHours(1));
        Assert.StartsWith(busy, vm.Devices.Tip);
        Assert.True(vm.RowsExpected);
        await host.Tell(true);
        Assert.StartsWith("Laptop", vm.Devices.Tip);
        Assert.Equal((reads, 1), (host.Reads.Count, host.Follows.Count));
        await host.Arrive(DeviceHost.Laptop);
        Assert.False(vm.RowsExpected);
        Assert.Equal("No match in downloaded activity", vm.EmptyText);
        reads = host.Reads.Count;
        var failed = DeviceHost.Laptop with { Problem = TextKey.RequestFailed };
        await host.Tell(null, failed, null, null, []);
        var error = vm.ReadError;
        await host.Tell(null, failed, null, DateTimeOffset.UtcNow.AddHours(1), []); // Behind the shown rows it is no loading.
        Assert.False(vm.RowsExpected);
        Assert.StartsWith(busy, vm.Devices.Tip);
        Assert.NotNull(error);
        Assert.Equal(error, vm.ReadError);
        Assert.Equal(reads, host.Reads.Count);
    }

    /// <summary>A wait belongs to the look that it slows down: another device, this one and a hidden window know nothing of it.</summary>
    [Fact]
    public async Task A_wait_ends_with_the_look_at_its_device()
    {
        var busy = ClientText.Format(ClientKey.DeviceWait, DeviceHost.Laptop.Name);
        var host = new DeviceHost();
        var study = DeviceHost.Laptop with { Id = new string(DeviceHost.LaptopId.Reverse().ToArray()), Name = "Study" };
        host.Devices.Add(study);
        using var vm = await OpenLaptop(host, answered: false);
        var soon = DateTimeOffset.UtcNow.AddHours(1);
        await host.Tell(true, retryAt: soon);
        var late = host.Output!;
        vm.Devices.Selected = (study.Account, study.Id);
        Assert.StartsWith("Study", vm.Devices.Tip);
        Assert.True(vm.Devices.Loading);
        await late(System.Text.Json.JsonSerializer.SerializeToElement(new { device = DeviceHost.Laptop, reading = true, retryAtUtc = soon }, ApiWire.Json));
        Assert.StartsWith("Study", vm.Devices.Tip);
        await host.Tell(true, study, retryAt: soon);
        vm.Devices.SetVisible(false);
        Assert.False(vm.Devices.Loading);
        Assert.DoesNotContain(busy, vm.Devices.Tip);
        vm.Devices.SetVisible(true);
        Assert.True(vm.Devices.Loading);
        await host.Tell(true, study, retryAt: soon);
        vm.Devices.Selected = (string.Empty, string.Empty);
        Assert.Equal((false, null, null), (vm.Devices.Loading, vm.Devices.Tip, vm.Devices.Message));
    }

    /// <summary>A device that has nothing new, sleeps, is off, is offline or waits for Wi-Fi: its history and the time of its newest line.</summary>
    [Fact]
    public async Task A_silent_device_shows_its_history_and_the_time_of_its_newest_line()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try {
            System.Globalization.CultureInfo.CurrentCulture = new("en-GB", false);
            var host = new DeviceHost();
            using var vm = await OpenLaptop(host, answered: false);
            await host.Arrive(DeviceHost.Laptop, new DateTimeOffset(new DateTime(2026, 12, 22, 14, 32, 5)));
            Assert.Equal(["Report.txt"], Titles(vm));
            Assert.Equal(["Laptop", "Latest downloaded activity: 22 December, 14:32", "Folder in Dropbox: " + DeviceHost.LaptopId],
                vm.Devices.Tip!.Split(Environment.NewLine));
            Assert.Null(vm.ReadError);
            host.ReportedAt = new DateTimeOffset(new DateTime(2026, 12, 21, 9, 5, 0));
            await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
            Assert.Equal(["Laptop", "View only. Report last updated 21/12/2026 09:05:00", "Folder in Dropbox: " + DeviceHost.LaptopId], vm.Devices.Tip!.Split(Environment.NewLine));
            await host.Arrive(DeviceHost.Laptop, null, null);
            Assert.Equal(["Laptop", "No report yet", "Folder in Dropbox: " + DeviceHost.LaptopId], vm.Devices.Tip!.Split(Environment.NewLine));
        } finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    /// <summary>Checks this case: a run that a pause ended on another device shows as paused.</summary>
    [Fact]
    public async Task A_run_that_a_pause_ended_on_another_device_shows_as_paused()
    {
        var host = new DeviceHost(RunHistory.Paused);
        using var vm = await OpenLaptop(host);
        vm.Show = "Runs";
        Assert.StartsWith(ClientText.Get(ClientKey.RunOutcomeStoppedByPause), Assert.Single(vm.Runs).Subtitle);
    }

    private static async Task<RunsViewModel> OpenRunOverMidnight(DeviceHost host, bool whole, string period = ActivityFilter.DefaultPeriod, int items = 2)
    {
        host.OverMidnight(whole, items);
        var vm = await OpenLaptop(host);
        vm.Period = period;
        vm.Show = "Runs";
        await vm.Runs.Single(r => r.Run!.Kind == RunHistory.Repair).ShowEvents!.ExecuteAsync();
        await host.Arrive(DeviceHost.Laptop); // Everything of the period is here.
        return vm;
    }
    private static readonly string HistoryMissing = global::SyncShark.Core.Contracts.Text.Get(TextKey.DeviceHistoryIncomplete);

    /// <summary>Checks this case: a run of another device that began before the period shows its events of the period and says that history is missing, with no Retry, as nothing failed.</summary>
    [Fact]
    public async Task A_run_of_another_device_from_before_the_period_says_that_history_is_missing()
    {
        var host = new DeviceHost();
        using var vm = await OpenRunOverMidnight(host, whole: false);
        Assert.Equal(["after midnight 1", "after midnight 0"], Titles(vm));
        Assert.Equal(HistoryMissing, vm.HeaderStatus);
        Assert.False(vm.Retry.CanExecute(null));
        Assert.Equal([DateTime.Today], host.Follows.Select(f => f.Since));
        vm.Show = "Runs"; // The period itself is whole.
        Assert.Null(vm.ReadError);
    }

    /// <summary>Checks this case: a run of another device whose log cannot be read offers Retry beside what is missing, until the log was read again.</summary>
    [Fact]
    public async Task An_unreadable_log_of_a_run_of_another_device_offers_Retry()
    {
        var host = new DeviceHost();
        using var vm = await OpenRunOverMidnight(host, whole: false);
        host.CutLogRefusal = "Unavailable";
        vm.Search = "any other search reads the page again";
        Assert.Empty(vm.Runs);
        Assert.True(vm.Retry.CanExecute(null));
        host.CutLogRefusal = null;
        await vm.Retry.ExecuteAsync();
        Assert.Equal(["after midnight 1", "after midnight 0"], Titles(vm));
        Assert.Equal(HistoryMissing, vm.ReadError);
        Assert.False(vm.Retry.CanExecute(null));
    }

    /// <summary>Checks this case: a run of another device whose events are all missing shows an empty list and says that history is missing, not that nothing matches.</summary>
    [Fact]
    public async Task A_run_of_another_device_without_any_event_here_says_that_history_is_missing()
    {
        using var vm = await OpenRunOverMidnight(new DeviceHost(), whole: false, items: 0);
        Assert.Empty(vm.Runs);
        Assert.Equal(HistoryMissing, vm.HeaderStatus);
        Assert.Equal(string.Empty, vm.RunsEmptyState);
    }

    /// <summary>Checks this case: with the longer period chosen the same run is whole and nothing is said to be missing.</summary>
    [Fact]
    public async Task A_run_of_another_device_within_the_longer_period_is_whole_and_says_nothing()
    {
        using var vm = await OpenRunOverMidnight(new DeviceHost(), whole: true, ActivityFilter.ThirtyDays);
        Assert.Equal(["after midnight 1", "after midnight 0", "before midnight"], Titles(vm));
        Assert.Null(vm.ReadError);
    }

    /// <summary>Checks this case: earlier pieces that arrive while the run is open take nothing away from what is shown, which stays marked as not whole, and no Retry asks for the old log.</summary>
    [Fact]
    public async Task Earlier_pieces_of_an_open_run_of_another_device_keep_its_shown_events()
    {
        var host = new DeviceHost();
        using var vm = await OpenRunOverMidnight(host, whole: false);
        int reads = host.Reads.Count;
        host.OverMidnight(whole: true, 2);
        await host.Arrive(DeviceHost.Laptop);
        Assert.Equal(["after midnight 1", "after midnight 0"], Titles(vm));
        Assert.Equal(reads, host.Reads.Count);
        Assert.Equal(HistoryMissing, vm.HeaderStatus);
        Assert.False(vm.Retry.CanExecute(null));
    }

    /// <summary>A recovered read follows new rows without another filter change.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Retry_returns_to_the_live_edge(bool scrolling)
    {
        var host = new DeviceHost();
        if (scrolling) for (int i = 0; i < TestHost.PageSize; i++) host.Append($"item-{i}.txt");
        using var vm = await OpenLaptop(host);
        int local = host.LocalCalls;
        if (scrolling) Assert.True(await vm.Scroll(ActivityRead.Older, 1));
        host.ReadFailure = new(ApiResult.Unavailable);
        if (scrolling) Assert.False(await vm.Scroll(ActivityRead.Newer, 1));
        else vm.Search = ".txt";
        Assert.NotNull(vm.ReadError);
        host.ReadFailure = null;
        await vm.Retry.ExecuteAsync();
        Assert.Null(vm.ReadError);
        Assert.NotEmpty(vm.Runs);
        host.Append("after.txt");
        await host.Arrive(DeviceHost.Laptop);
        Assert.Equal("after.txt", Titles(vm)[0]);
        Assert.Equal(local, host.LocalCalls);
    }

    /// <summary>A late reply belongs only to the selection that launched it.</summary>
    [Fact]
    public async Task Leaving_this_device_hides_its_pending_repair_and_discards_superseded_output()
    {
        var repair = new TaskCompletionSource<ApiResult>();
        var host = new DeviceHost { Repair = repair.Task };
        using var vm = new RunsViewModel(new SynchronousDispatcher(), host, new RecordingExternalActions()) { Account = () => DeviceHost.Account };
        await vm.ApplyPairsAsync(host.Pairs, true, requestedPair: TestHost.DesignPairId);
        var action = vm.SyncNowCommand.ExecuteAsync();
        Assert.False(action.IsCompleted);
        vm.Devices.IsOpen = true;
        vm.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
        var stale = host.Output!;
        await vm.Devices.Refresh.ExecuteAsync();
        await host.Arrive(DeviceHost.Laptop);
        await stale(JsonSerializer.SerializeToElement(new DeviceActivity(DeviceHost.Newer), ApiWire.Json));
        repair.SetResult(new(ApiResult.Unavailable));
        await action;
        Assert.Null(vm.ActionMessage);
        Assert.Null(vm.ReadError);
        Assert.Equal(["Report.txt"], Titles(vm));
    }

    /// <summary>A new name alone reaches the open page, its picker and its pairs.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_renamed_device_shows_its_new_name_on_the_open_page(bool lateList)
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host);
        var list = new TaskCompletionSource<ApiResult>();
        host.PendingList = list.Task;
        var listing = vm.Devices.ListAgain.ExecuteAsync();
        Assert.True(vm.Devices.Listing);
        var reply = new ApiResult(ApiResult.Ok, host.Devices.ToArray());
        if (!lateList) { list.SetResult(reply); await listing; }
        await host.Arrive(DeviceHost.Laptop with { Name = "Travel laptop", Pairs = new Dictionary<string, string> { [DeviceHost.PairId] = "Renamed pair" } });
        if (lateList) { list.SetResult(reply); await listing; }
        Assert.False(vm.Devices.Listing);
        await vm.ApplyPairsAsync(host.Pairs, true);
        Assert.StartsWith("Travel laptop" + Environment.NewLine, vm.Devices.Tip);
        Assert.Contains(vm.Devices.Options, o => o.Value == "Travel laptop");
        Assert.Contains(vm.PairOptions, p => p.Name == "Renamed pair");
        Assert.Equal("Renamed pair", vm.Runs.Single().PairName);
        var options = vm.Devices.Options;
        var pairs = vm.PairOptions;
        var names = new List<string?>();
        vm.Devices.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        await host.Arrive(vm.Devices.Chosen!, DateTimeOffset.Now);
        Assert.Equal(nameof(vm.Devices.Tip), Assert.Single(names));
        Assert.Same(options, vm.Devices.Options);
        Assert.Same(pairs, vm.PairOptions);
    }

    /// <summary>A reinstalled phone is a new device beside its old entry; a device that sent nothing is not in the list.</summary>
    [Fact]
    public async Task Devices_of_one_name_show_the_start_of_their_ID_and_only_devices_that_sent_something_are_listed()
    {
        var host = new DeviceHost();
        host.Devices.AddRange([new(DeviceHost.Account, "00000000000000000000000000000000", "Phone", new Dictionary<string, string>()),
            new(DeviceHost.Account, "f00d0000000000000000000000000003", "Phone", new Dictionary<string, string>())]);
        using var vm = await OpenLaptop(host);
        Assert.Equal(["This PC", "Laptop", "Phone (00000000)", "Phone (f00d0000)"], vm.Devices.Options.Select(o => o.Value));
    }

    /// <summary>A newer format shows the name and what to do; a missing piece keeps the rows. Neither claims that nothing matches.</summary>
    [Theory]
    [InlineData(TextKey.DeviceFormatNewer, "Update Sync Shark on this device to view the other device's history.")]
    [InlineData(TextKey.DeviceHistoryIncomplete, "Part of this device's history is missing or could not be read.")]
    public async Task A_device_whose_history_cannot_be_shown_whole_says_why_and_never_no_match(TextKey problem, string words)
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host, answered: false);
        vm.Search = "nothing has this name";
        Assert.Empty(vm.Runs);
        Assert.Equal(string.Empty, vm.EmptyText); // Still loading.
        vm.Search = string.Empty;
        await host.Arrive(DeviceHost.Laptop, DateTimeOffset.Now);
        Assert.Equal(["Report.txt"], Titles(vm));
        await host.Arrive(problem == TextKey.DeviceFormatNewer ? DeviceHost.Newer : DeviceHost.Laptop with { Problem = problem });
        host.End(new(ApiResult.Partial, Refusal: problem));
        if (problem == TextKey.DeviceFormatNewer) {
            Assert.Empty(vm.Runs);
            Assert.Equal("Laptop", vm.Devices.Tip);
            Assert.Empty(vm.PairOptions);
        } else Assert.Equal(["Report.txt"], Titles(vm));
        vm.Search = "nothing has this name";
        Assert.StartsWith("Laptop", vm.Devices.Tip);
        Assert.Equal(words, vm.ReadError);
        Assert.Equal(string.Empty, vm.EmptyText);
        Assert.Equal(problem == TextKey.DeviceFormatNewer ? null : string.Empty, vm.RunsEmptyState);
        await vm.Retry.ExecuteAsync();
        Assert.Equal([true, true], host.Follows.Select(f => f.Ask)); // Retry asks as Refresh does.
        await host.Arrive(DeviceHost.Laptop);
        Assert.Null(vm.ReadError);
        Assert.Equal("No match in downloaded activity", vm.EmptyText);
    }

    /// <summary>Without internet the known devices and rows stay, both say why and offer Retry, and a question that never left is repeated.</summary>
    [Fact]
    public async Task Offline_keeps_the_downloaded_devices_and_rows_and_offers_Retry()
    {
        var offline = new ApiResult(ApiResult.Unavailable, Refusal: TextKey.DeviceHistoryOffline);
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host, answered: false);
        host.End(offline);
        Assert.Equal("This history is not available offline.", vm.ReadError);
        Assert.Equal(["Report.txt"], Titles(vm));
        vm.Search = "Report"; // A filter starts no new attempt.
        Assert.Single(host.Follows);
        await vm.Retry.ExecuteAsync();
        Assert.Equal([true, true], host.Follows.Select(f => f.Ask));
        await host.Arrive(DeviceHost.Laptop with { Problem = TextKey.RequestFailed });
        Assert.Equal("Refresh: Sync Shark could not do that. Check whether it took effect before trying again.", vm.ReadError);
        await vm.Retry.ExecuteAsync();
        Assert.Equal([true, true, true], host.Follows.Select(f => f.Ask));
        await host.Arrive(DeviceHost.Laptop);
        Assert.Null(vm.ReadError);
        host.ListReply = offline;
        vm.Devices.IsOpen = false;
        vm.Devices.IsOpen = true;
        Assert.Equal("This history is not available offline.", vm.Devices.ListStatus);
        Assert.Contains(vm.Devices.Options, o => o.Value == "Laptop");
        host.ListReply = null;
        await FailureLog.Presses(() => vm.Devices.ListAgain.ExecuteAsync(), nameof(ClientKey.Retry));
        Assert.Null(vm.Devices.ListStatus);
    }

    /// <summary>Another device's page acts on nothing: no Repair, no open; copying a path stays, in that device's own words.</summary>
    [Fact]
    public async Task Another_devices_page_is_read_only_and_uses_its_own_words()
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host);
        int local = host.LocalCalls;
        vm.OpenPair = _ => Task.CompletedTask;
        vm.SelectPair(DeviceHost.PairId);
        await host.Arrive(DeviceHost.Laptop);
        Assert.Null(vm.RepairTarget);
        Assert.False(vm.SyncNowCommand.CanExecute(null));
        var row = Assert.Single(vm.Runs);
        Assert.Null(row.OpenPairCommand);
        Assert.Null(row.OpenPathCommand);
        Assert.NotNull(row.CopyPathCommand);
        Assert.Equal("Downloaded to notebook", row.Subtitle);
        Assert.Equal("Laptop pair", row.PairName);
        Assert.Contains(vm.Choices.Operations, choice => choice.Label == "Keep on This notebook");
        vm.Choices.Operations.Single(choice => choice.Label == "Download").Selected = true;
        Assert.Equal(local, host.LocalCalls); // Neither progress nor a wait on a log of this device.
        vm.Devices.Selected = (string.Empty, string.Empty);
        Assert.Null(vm.Devices.Tip);
        Assert.Contains(vm.Choices.Operations, choice => choice.Label == "Keep on This PC");
        Assert.True(vm.Choices.Operations.Single(choice => choice.Label == "Download").Selected);
        Assert.Equal(host.Pairs.Select(p => p.Definition.Name).Prepend(PairOption.All.Name), vm.PairOptions.Select(p => p.Name));
        Assert.True(host.Following.IsCancellationRequested);
    }

    /// <summary>The page follows only on screen and with a usable host. Coming back or a longer period asks the device nothing; Refresh does.</summary>
    [Fact]
    public async Task Following_stops_off_screen_and_only_Refresh_asks_again()
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host);
        foreach (var (stop, start) in new (Action, Action)[] {
            (() => vm.Devices.SetVisible(false), () => vm.Devices.SetVisible(true)),
            (() => vm.Devices.SetScreen(false), () => vm.Devices.SetScreen(true)),
            (() => _ = vm.ApplyPairsAsync([], false), () => _ = vm.ApplyPairsAsync(host.Pairs, true)) }) {
            var count = host.Follows.Count;
            stop();
            Assert.True(host.Following.IsCancellationRequested);
            Assert.Equal(count, host.Follows.Count);
            start();
            Assert.Equal(count + 1, host.Follows.Count);
            Assert.False(host.Follows[^1].Ask);
        }
        vm.Period = "SevenDays";
        Assert.Equal((DateTime.Today.AddDays(-6), false), (host.Follows[^1].Since, host.Follows[^1].Ask));
        var last = host.Follows.Count;
        vm.Period = "Today"; // Already covered.
        Assert.Equal(last, host.Follows.Count);
        await vm.Devices.Refresh.ExecuteAsync();
        Assert.True(host.Follows[^1].Ask);
    }

    /// <summary>A request that failed asks again with the next call; one that a later group recovered does not.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Only_a_request_that_still_fails_is_asked_again(bool recovered)
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host);
        await host.Arrive(DeviceHost.Laptop with { Problem = TextKey.RequestFailed });
        if (recovered) await host.Arrive(DeviceHost.Laptop);
        vm.Period = "SevenDays";
        Assert.Equal((DateTime.Today.AddDays(-6), !recovered), (host.Follows[^1].Since, host.Follows[^1].Ask));
        await host.Arrive(DeviceHost.Laptop with { Problem = TextKey.RequestFailed });
        if (recovered) await host.Arrive(DeviceHost.Laptop);
        var count = host.Follows.Count;
        vm.Devices.SetScreen(false);
        vm.Devices.SetScreen(true);
        Assert.Equal((count + 1, !recovered), (host.Follows.Count, host.Follows[^1].Ask));
    }

    private sealed class ReplyDispatcher : IUiDispatcher
    {
        internal TaskCompletionSource<Action>? HoldNext;
        public void Invoke(Action action)
        {
            if (Interlocked.Exchange(ref HoldNext, null) is { } hold) hold.SetResult(action);
            else action();
        }
    }

    /// <summary>A group reports its start and its final joined count, not a notification per piece.</summary>
    [Fact]
    public async Task One_wave_of_a_hundred_pieces_replaces_the_display_once()
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host);
        int reads = host.Reads.Count, messages = 0, redraws = 0;
        var output = host.Output!;
        vm.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(vm.Reading) && !vm.Reading) redraws++;
        };
        async Task Send(bool reading)
        {
            await output(JsonSerializer.SerializeToElement(new DeviceActivity(DeviceHost.Laptop, Report: [], Reading: reading, History: host.History), ApiWire.Json));
            messages++;
        }
        await Send(true);
        for (int piece = 0; piece < 100; piece++) {
            host.Append($"piece-{piece}.txt");
            host.History++;
        }
        await Send(false);
        Assert.Equal((1, 2, 1), (host.Reads.Count - reads, messages, redraws));
        Assert.Equal("piece-99.txt", vm.Runs.First().Title);
    }

    /// <summary>A successful listing can complete an empty search without adding any pieces.</summary>
    [Fact]
    public async Task Missing_history_clears_once_for_an_empty_search()
    {
        var host = new DeviceHost { NothingHere = true };
        using var vm = await OpenLaptop(host, answered: false);
        var report = DeviceHost.Reported();
        await host.Tell(true, DeviceHost.Laptop with { Problem = TextKey.DeviceHistoryOffline }, null, null, report);
        int before = host.Reads.Count;
        await host.Tell(false, null, null, null, report);
        await host.Tell(false, null, null, null, report);
        Assert.Equal(before + 1, host.Reads.Count);
        Assert.Equal(ClientText.Get(ClientKey.DeviceNoMatch), vm.EmptyText);
    }

    /// <summary>A changed pair label is a search input, unlike the notices in its report.</summary>
    [Fact]
    public async Task Renamed_pair_reopens_a_standing_search_but_a_notice_does_not()
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host);
        vm.Search = "Revised";
        var before = host.Reads.Count;
        await host.Tell(null, DeviceHost.Laptop, null, null, DeviceHost.Reported());
        Assert.Equal(before, host.Reads.Count);
        var renamed = DeviceHost.Laptop with { Pairs = new Dictionary<string, string> { [DeviceHost.PairId] = "Revised" } };
        await host.Tell(null, renamed, null, null, DeviceHost.Reported());
        Assert.Equal(before + 1, host.Reads.Count);
        Assert.Equal("Revised", host.Reads[^1].Query.Search);
        Assert.Equal("Revised", Assert.Single(vm.Runs).PairName);
    }

    /// <summary>A local failure takes priority over the device refusal until the page succeeds.</summary>
    [Fact]
    public async Task Page_failure_owns_retry_even_when_the_device_has_a_problem()
    {
        var host = new DeviceHost();
        using var vm = await OpenLaptop(host);
        host.ReadFailure = new(ApiResult.Unavailable);
        vm.Search = "Report";
        await host.Tell(null, DeviceHost.Laptop with { Problem = TextKey.DeviceHistoryOffline });
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), vm.ReadError);
        Assert.Empty(vm.EmptyText);
        host.ReadFailure = null;
        await vm.Retry.ExecuteAsync();
        Assert.Single(host.Follows);
        Assert.NotEmpty(vm.Runs);
        Assert.Equal(vm.Devices.Message, vm.ReadError);
    }

    /// <summary>The next wait is visible while the preceding query is held.</summary>
    [Fact]
    public async Task Wide_read_does_not_hold_a_moving_wait_or_miss_an_older_piece()
    {
        var host = new DeviceHost();
        var dispatcher = new ReplyDispatcher();
        using var vm = await OpenLaptop(host, dispatcher: dispatcher);
        var held = dispatcher.HoldNext = new TaskCompletionSource<Action>();
        vm.Search = ".txt";
        var release = await held.Task;
        var count = host.Reads.Count;
        var latest = DateTimeOffset.UtcNow;
        host.Append("older.txt");
        await host.Arrive(DeviceHost.Laptop, latest);
        await host.Tell(true, DeviceHost.Laptop, latest, latest.AddMinutes(1));
        await host.Tell(true, DeviceHost.Laptop, latest, latest.AddMinutes(2));
        Assert.Equal(latest.AddMinutes(2), vm.Devices.RetryAt);
        Assert.Equal(count, host.Reads.Count);
        release();
        Assert.Equal(count + 1, host.Reads.Count);
        Assert.Contains("older.txt", Titles(vm));
    }

    /// <summary>A download supersedes the last upward read even before its reply reaches the page.</summary>
    [Fact]
    public async Task An_arrival_while_returning_to_the_newest_rows_is_shown()
    {
        var host = new DeviceHost();
        for (int i = 0; i < TestHost.PageSize; i++) host.Append($"item-{i}.txt");
        var dispatcher = new ReplyDispatcher();
        using var vm = await OpenLaptop(host, dispatcher: dispatcher);
        int local = host.LocalCalls;
        Assert.True(await vm.Scroll(ActivityRead.Older, 1));
        var held = dispatcher.HoldNext = new TaskCompletionSource<Action>();
        var returning = vm.Scroll(ActivityRead.Newer, 1);
        Assert.False(returning.IsCompleted);
        var reply = await held.Task;
        host.Append("arrived.txt");
        await host.Arrive(DeviceHost.Laptop);
        reply();
        await returning;
        Assert.Equal("arrived.txt", Titles(vm)[0]);
        Assert.Equal(local, host.LocalCalls);
    }

    /// <summary>What arrives while older rows are shown leaves them alone and shows on the way back up.</summary>
    [Fact]
    public async Task An_arrival_does_not_move_a_reader_of_older_rows()
    {
        var host = new DeviceHost();
        for (int i = 0; i < TestHost.PageSize + 5; i++) host.Append($"file-{i}.txt");
        using var vm = await OpenLaptop(host);
        int local = host.LocalCalls;
        Assert.True(await vm.Scroll(ActivityRead.Older, 3));
        var older = Titles(vm);
        host.AnotherLog("arrived.txt");
        await host.Arrive(DeviceHost.Laptop);
        Assert.Equal(older, Titles(vm));
        Assert.True(await vm.Scroll(ActivityRead.Newer, 1));
        Assert.Equal(local, host.LocalCalls);
        Assert.True(await vm.Scroll(ActivityRead.Newer, 2));
        Assert.Equal("arrived.txt", Titles(vm)[0]);
        Assert.Equal(local, host.LocalCalls);
    }

    /// <summary>The search of Files keeps the device and includes failed downloads.</summary>
    [Fact]
    public async Task Activity_by_name_keeps_the_laptop_and_finds_a_failure_there()
    {
        var host = new DeviceHost();
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host);
        await shell.LoadAsync();
        var runs = shell.Runs;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == runs);
        shell.WindowShown(true);
        runs.Devices.IsOpen = true;
        runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
        Assert.True(runs.Devices.Away);
        var entry = shell.Navigation.Single(n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel);
        shell.SelectedNavigation = entry;
        var files = (Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel)entry.ViewModel;
        files.Selection([new(new("Report.txt", false), "")]);
        await files.RowActions.Single(a => a.Label == "Search Activity by Name").Command.ExecuteAsync();
        Assert.True(runs.Devices.Away);
        Assert.Equal(DeviceHost.Account, shell.SelectedAccountId);
        var request = host.Reads[^1];
        Assert.Equal(DeviceHost.LaptopId, request.Device);
        Assert.Equal("Report.txt", request.Query.Search);
        var state = new FakeHostState();
        var laptop = new ReleasedCommandHost(runs.Devices.Pairs, state);
        var log = new FakeRunState("remote", DeviceHost.PairId, RunHistory.AutoSync, "trigger", DateTimeOffset.Now);
        log.Append(new(RunEventKind.Effect, "Download", "Folder/Report.txt", "denied", "Failed"));
        log.Append(new(RunEventKind.Effect, "Download", "Other.txt", "denied", "Failed"));
        state.Runs.Add(log.RunId, log);
        host.ReadFailure = await laptop.Call(global::Massdex.SyncShark.Desktop.Host.HostMethods.For<ActivityRequest>(), request);
        await host.Arrive(DeviceHost.Laptop);
        var row = Assert.Single(runs.Runs);
        Assert.Equal(("Folder/Report.txt", "Could not sync"), (row.Line.Event.Path, row.Subtitle));
        Assert.Null(row.OpenPairCommand);
    }

    /// <summary>Among all accounts an entry names its account and picking it chooses that account; another account or a pair asked for by Explorer returns to this device.</summary>
    [Fact]
    public async Task Picking_among_all_accounts_chooses_the_account_and_leaving_it_returns_to_this_device()
    {
        var host = new DeviceHost();
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host);
        await shell.LoadAsync();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        shell.WindowShown(true);
        var devices = shell.Runs.Devices;
        devices.IsOpen = true;
        var label = AccountName.Label(shell.Accounts.Names, DeviceHost.Account);
        Assert.Equal($"Laptop ({label})", devices.Options.Single(o => o.Key.Id == DeviceHost.LaptopId).Value);
        devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
        Assert.Equal(DeviceHost.Account, shell.SelectedAccountId);
        Assert.StartsWith("Laptop" + Environment.NewLine, devices.Tip);
        Assert.Single(host.Follows);
        Assert.Equal(["Report.txt"], Titles(shell.Runs));
        shell.SelectedAccountId = string.Empty;
        Assert.False(devices.Away);
        Assert.True(host.Following.IsCancellationRequested);
        devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
        Assert.True(devices.Away);
        await shell.ShowItemHistory(TestHost.DesignPairId, "Notes.txt", false);
        Assert.False(devices.Away);
        Assert.Equal(TestHost.DesignPairId, shell.Runs.SelectedPair!.PairId);
    }
}
