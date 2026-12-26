using SyncShark.Cli.Shared;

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
}
