using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The shell: first read, navigation, reachability, start and the startup banner.</summary>
public sealed class ShellViewModelTests
{
    /// <summary>Only transitions at the shell seam are recorded, including denied transitions.</summary>
    [Fact]
    public async Task Navigation_records_each_different_target_request_once()
    {
        var root = System.IO.Directory.CreateTempSubdirectory();
        try {
            var host = TestHost.CreateHost();
            using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
            await shell.LoadAsync();
            using var log = global::SyncShark.Cli.Shared.LogFiles.OpenApp(root.FullName);
            var home = shell.SelectedNavigation!;
            var activity = shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
            shell.SelectedNavigation = home;
            activity.IsEnabled=false; shell.SelectedNavigation=activity;
            Assert.Same(home.ViewModel,shell.CurrentViewModel);
            activity.IsEnabled=true; shell.SelectedNavigation=activity;
            shell.SelectedNavigation=activity; await shell.RefreshAsync();
            var directory=global::SyncShark.Core.Contracts.ResourceNames.LogDirectory(root.FullName);
            log.Dispose();
            var lines=System.IO.File.ReadAllLines(Assert.Single(System.IO.Directory.GetFiles(directory)));
            Assert.Equal(2,lines.Length);
            Assert.All(lines,line=>Assert.EndsWith("\tNavigate\t"+shell.Runs.GetType().Name+"\t\tRequested",line));
        } finally { root.Delete(true); }
    }

    /// <summary>An account chosen in the header, or All Accounts there or in Files, leaves one line without a name. The same account, a choice that the
    /// draft question refuses, and an account that is gone leave none.</summary>
    [Fact]
    public async Task An_account_chosen_leaves_one_line_when_the_choice_took_effect()
    {
        var host = TestHost.CreateHost(); var dialogs = new RecordingDialogService { ConfirmResult = true };
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),dialogs,new RecordingExternalActions(),host.Commands);
        await shell.LoadAsync(); await shell.Accounts.LoadAccounts();
        var files = shell.Navigation.Select(n=>n.ViewModel).OfType<Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel>().Single();
        async Task<string[]> Lines(Func<Task> act)
        {
            using var log = new FailureLog(); await act();
            return log.Lines().Select(l=>l.Split('\t')).Where(f=>f[2]==global::SyncShark.Cli.Shared.LogFiles.Navigate).Select(f=>f[3]+" "+f[4]).ToArray();
        }
        Task Choose(string id) { shell.SelectedAccountId = id; return Task.CompletedTask; }
        Assert.Equal(["Account "],await Lines(()=>Choose(TestHost.WorkAccountId))); Assert.Equal(TestHost.WorkAccountId,shell.SelectedAccountId);
        Assert.Empty(await Lines(()=>Choose(TestHost.WorkAccountId)));
        shell.PairsPage.SelectPair(host.Commands.Pairs.First(p => p.Definition.ConnectionId == TestHost.WorkAccountId).Definition.Id);
        shell.PairsPage.Draft = "FileName:pending.txt";
        Assert.Empty(await Lines(()=>Choose(""))); Assert.Equal(TestHost.WorkAccountId,shell.SelectedAccountId); Assert.Equal(1,dialogs.DraftQuestions);
        await shell.PairsPage.Discard.ExecuteAsync();
        Assert.Equal(["Account "],await Lines(()=>files.Go.ExecuteAsync(files.AccountsRoot))); Assert.Empty(shell.SelectedAccountId);
        shell.SelectedAccountId = TestHost.WorkAccountId;
        Assert.Empty(await Lines(()=>shell.Accounts.Disconnect.ExecuteAsync(TestHost.WorkAccountId))); Assert.Empty(shell.SelectedAccountId);
    }

    /// <summary>Notifications received during a status read must coalesce without losing the final idle state.</summary>
    [Fact]
    public async Task Status_burst_during_a_read_needs_only_one_followup_to_show_idle() {
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Compare)};
        var commands=new StatusPairsHost(new([a])); commands.Set(a);
        var client=TestHost.CreateHost(); var proxy=new TestHostProxy(client); var status=await client.GetStatusAsync(default);
        using var shell=new ShellViewModel(proxy,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),commands);
        await shell.LoadAsync(); shell.WindowShown(true);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int reads=0,active=0,peak=0,light=0;
        commands.Sent=o=>{if(o is PairId) Interlocked.Increment(ref light);};
        proxy.StatusHook=async _=>{var rows=commands.Pairs.ToArray(); var n=++reads; peak=Math.Max(peak,++active); if(n==1) await release.Task; active--; return status with {Pairs=rows};};
        var first=shell.RefreshAsync(); foreach(var kind in new[]{global::SyncShark.Core.Contracts.PairActivityKind.Apply,global::SyncShark.Core.Contracts.PairActivityKind.Idle}) {
            commands.Set(a with {Activity=new(kind)}); commands.Signal();
        }
        Assert.Equal(1,reads); release.SetResult(); await first; Assert.Equal(2,reads); Assert.Equal(1,peak); Assert.Equal(0,light);
        var home=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        Assert.Equal(global::SyncShark.Core.Contracts.PairActivityKind.Idle,home.Selected!.Activity?.Kind); Assert.NotNull(home.Card);
    }

    /// <summary>The Moves link on Home filters Activity by moves for the pair shown there until the user picks another filter.</summary>
    [Theory, InlineData(""), InlineData(TestHost.TeamPairId)]
    public async Task Home_moves_link_sets_the_operation_filter_until_an_independent_filter_change(string pair)
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
        await shell.LoadAsync();
        var home = Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        home.Period = "SevenDays"; home.SelectedPairId = pair;
        await home.OpenCount.ExecuteAsync(home.Counts.Single(count => count.Label == ClientText.Get(ClientKey.HomeMoves)).Category);
        Assert.Same(shell.Runs, shell.CurrentViewModel);
        Assert.Equal(pair, shell.Runs.SelectedPair!.PairId);
        Assert.Equal("SevenDays", shell.Runs.Period);
        Assert.Equal(3, shell.Runs.OperationCategory);
        shell.Runs.Search = "notes";
        Assert.Null(shell.Runs.OperationCategory);
    }

    private sealed class FailingHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public bool Fail { get; set; }
        public override Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement,Task> output, CancellationToken ct) =>
            Host.StreamAsync(method, input, output, ct);
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) => Fail ? throw new System.IO.IOException("pipe closed") : Host.Call(method, input, ct);
    }

    [Fact]
    public async Task Explorer_history_in_another_account_asks_once_and_reads_only_the_requested_pair()
    {
        var host = TestHost.CreateHost(); var reader = new TestHostProxy(host);
        var dialogs = new RecordingDialogService { DraftAnswer = DraftChoice.Save };
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),dialogs,new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        var personal = host.Commands.Pairs.First(p => p.Definition.ConnectionId != TestHost.WorkAccountId).Definition.Id;
        var work = host.Commands.Pairs.First(p => p.Definition.ConnectionId == TestHost.WorkAccountId).Definition.Id;
        shell.SelectedAccountId = TestHost.WorkAccountId;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs); // Activity on all of Work's pairs
        reader.ActivityCalls.Clear();
        await shell.ShowItemHistory(personal, "notes.txt", false);
        Assert.Empty(shell.SelectedAccountId);
        Assert.Equal(personal, shell.Runs.SelectedPair!.PairId);
        Assert.Equal(personal, Assert.Single(reader.ActivityCalls).Pair); // no unfiltered read first

        shell.SelectedAccountId = TestHost.WorkAccountId;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.SelectPair(work);
        shell.PairsPage.Draft = "FileName:pending.txt";
        var asked = dialogs.DraftQuestions; var hold = new TaskCompletionSource(); host.Commands.HoldReplies = hold.Task; reader.ActivityCalls.Clear();
        var opening = shell.ShowItemHistory(personal, "notes.txt", false);
        Assert.Equal(TestHost.WorkAccountId, shell.SelectedAccountId); Assert.Same(shell.PairsPage, shell.CurrentViewModel); Assert.Empty(reader.ActivityCalls); // nothing moves while Save is held
        hold.SetResult(); host.Commands.HoldReplies = null; await opening;
        Assert.Equal(asked + 1, dialogs.DraftQuestions);
        Assert.Empty(shell.SelectedAccountId); Assert.Same(shell.Runs, shell.CurrentViewModel);
        Assert.Equal(personal, Assert.Single(reader.ActivityCalls).Pair);
    }

    [Fact]
    public async Task A_failed_save_while_opening_a_pair_from_an_activity_row_is_shown()
    {
        var host = TestHost.CreateHost(); var released = new FailingHost(host.Commands);
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService { DraftAnswer = DraftChoice.Save },new RecordingExternalActions(),released);
        await shell.LoadAsync();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        var row = shell.Runs.Runs.First(r => r.OpenPairCommand != null);
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.SelectPair(host.Commands.Pairs.First(p => p.Definition.Id != row.Line.Pair).Definition.Id);
        shell.PairsPage.Draft = "FileName:pending.txt";
        released.Fail = true;
        await row.OpenPairCommand!.ExecuteAsync();
        Assert.Same(shell.PairsPage, shell.CurrentViewModel);
        Assert.Equal("pipe closed", shell.PairsPage.ErrorMessage);
        Assert.Equal("FileName:pending.txt", shell.PairsPage.Draft);
    }

    /// <summary>An unchanged status refresh must not reopen Activity.</summary>
    [Fact]
    public async Task Activity_opens_at_start_not_on_navigation_or_unchanged_status()
    {
        var host = TestHost.CreateHost(); var reader = new TestHostProxy(host);
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        var homeReads = reader.ActivityCalls.Count;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        var activityReads = reader.ActivityCalls.Count;
        Assert.Equal(1,homeReads);
        Assert.Equal(homeReads,activityReads);
        await shell.RefreshAsync(); Assert.Equal(activityReads, reader.ActivityCalls.Count);
    }

    /// <summary>Only a targeted Home link should restart an unchanged, settled Activity query.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Activity_return_reuses_populated_and_exhausted_history(bool empty)
    {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host);
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), reader);
        var lists = 0;
        reader.ListLogsHook = (q,ct) => { lists++; return reader.Inner.ListLogsAsync(q,ct); };
        await shell.LoadAsync();
        var home = shell.SelectedNavigation;
        var activity = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        shell.SelectedNavigation = activity;
        if (empty) {
            shell.Runs.SelectPair(TestHost.DesignPairId);
            shell.Runs.Search = "no-matching-history-item";
            Assert.Null(shell.Runs.ReadError);
        }
        Assert.False(shell.Runs.Reading);
        Assert.Equal(empty, shell.Runs.Runs.Count == 0);
        Assert.Equal(0, lists);
        Assert.Equal(0, reader.HistoryReads);
        var requests = reader.ActivityCalls.Count;
        Assert.True(requests > 0);
        var rows = shell.Runs.Runs.ToArray();
        shell.SelectedNavigation = home;
        lists = 0;
        var pages = reader.HistoryReads;
        shell.SelectedNavigation = activity;
        Assert.Equal((0, 0), (lists, reader.HistoryReads - pages));
        Assert.Equal(requests, reader.ActivityCalls.Count);
        Assert.Equal(rows, shell.Runs.Runs);
        Assert.False(shell.Runs.Reading);
    }

    /// <summary>One request replaces the old Activity scope without changing the account or Files folder.</summary>
    [Theory, InlineData(""), InlineData(TestHost.WorkAccountId)]
    public async Task Activity_by_name_opens_with_the_complete_selection(string account)
    {
        var reader = new TestHostProxy(TestHost.CreateHost());
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), reader);
        await shell.LoadAsync();
        shell.SelectedAccountId = account;
        await shell.ShowItemHistory(TestHost.DesignPairId, "old.txt", false);
        var runs = shell.Runs;
        runs.Choices.Operations.First().Selected = true;
        runs.Choices.FileTypes.First().Selected = true;
        runs.OperationCategory = global::SyncShark.Cli.Shared.RunHistory.Move;
        var entry = shell.Navigation.Single(n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel);
        shell.SelectedNavigation = entry;
        var files = (Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel)entry.ViewModel;
        files.Visit(new(TestHost.WorkAccountId, "Parent"));
        var place = files.Current;
        files.Selection([new(new("Sample.txt", false), place.Path)]);
        reader.ActivityCalls.Clear();
        await files.RowActions.Single(a => a.Label == "Search Activity by Name").Command.ExecuteAsync();
        Assert.Same(runs, shell.CurrentViewModel);
        Assert.Equal(account, shell.SelectedAccountId);
        Assert.Equal(place, files.Current);
        var request = Assert.Single(reader.ActivityCalls);
        Assert.Equal(ActivityRead.Open, request.Action);
        Assert.Equal(account, request.Account ?? "");
        Assert.Null(request.Pair);
        Assert.Null(request.Device);
        var query = request.Query;
        Assert.Equal(("Sample.txt", ActivityFilter.AllActivity), (query.Search, query.Show));
        Assert.Equal(ActivityFilter.Bounds(DateTime.Today, runs.RetentionDays), (query.Since, query.Until));
        Assert.Null(query.Path);
        Assert.Null(query.Category);
        Assert.Empty(query.Operations);
        Assert.Empty(query.Types);
        Assert.Equal(ActivityFilter.ThirtyDays, runs.Period);
    }

    /// <summary>Reopening the same search reuses the page, but not its old detail panel.</summary>
    [Fact]
    public async Task Activity_by_name_closes_detail_even_when_the_selection_is_unchanged()
    {
        var reader = new TestHostProxy(TestHost.CreateHost());
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), reader);
        await shell.LoadAsync();
        var entry = shell.Navigation.Single(n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel);
        shell.SelectedNavigation = entry;
        var files = (Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel)entry.ViewModel;
        files.Visit(new(TestHost.WorkAccountId, "Folder"));
        files.Selection([new(new(FakeStrings.Get("SampleBrandGuide"), false), "Folder")]);
        var action = files.RowActions.Single(a => a.Label == ClientText.Get(ClientKey.FilesSearchActivity));
        await action.Command.ExecuteAsync();
        shell.Runs.Detail = shell.Runs.Runs.First();
        shell.SelectedNavigation = entry;
        Assert.NotNull(shell.Runs.Detail);
        reader.ActivityCalls.Clear();
        await action.Command.ExecuteAsync();
        Assert.Null(shell.Runs.Detail);
        Assert.Empty(reader.ActivityCalls);
    }

    /// <summary>View all is an explicit query even when the selected pair already matches Activity.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Activity_return_from_Home_view_all_refreshes_the_target(bool all)
    {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host);
        var lists = new List<string>();
        reader.ListLogsHook = (q,ct) => { lists.Add(q.Pair); return host.ListLogsAsync(q,ct); };
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        var home = shell.SelectedNavigation!;
        var page = Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(home.ViewModel);
        page.SelectedPairId = all ? PairOption.All.PairId : TestHost.DesignPairId;
        await page.RunsPage.ExecuteAsync();
        shell.Runs.Search = "no-matching-history-item";
        shell.SelectedNavigation = home;
        reader.ActivityCalls.Clear();
        lists.Clear();
        await page.RunsPage.ExecuteAsync();
        Assert.Same(shell.Runs, shell.CurrentViewModel);
        Assert.Equal(page.SelectedPairId, shell.Runs.SelectedPair!.PairId);
        Assert.Empty(shell.Runs.Search);
        Assert.NotEmpty(shell.Runs.Runs);
        Assert.Empty(lists);
        Assert.Equal(all ? null : TestHost.DesignPairId, Assert.Single(reader.ActivityCalls).Pair);
    }

    /// <summary>A hidden rotation warms both logs before navigation, without a growth or click read.</summary>
    [Fact]
    public async Task Activity_return_merges_a_log_rotated_while_hidden()
    {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host);
        var status = await host.GetStatusAsync(default);
        var pair = TestHost.Pair(status,TestHost.DesignPairId) with { CurrentLog = "first" };
        reader.StatusHook = _ => Task.FromResult(status with { Pairs = [pair] });
        reader.WatchHook = (_, ct) => new TaskCompletionSource<ApiResult>().Task.WaitAsync(ct);
        var logs = new List<string> { "first" };
        var reads = new List<string>();
        reader.ActivityRequestHook = (q, _) => {
            var log = q.Growth?.Log ?? pair.CurrentLog!;
            reads.Add(log);
            var ids = logs.AsEnumerable().Reverse().ToArray();
            var rows = ids.Select(id => new HistoryRow(new(1, pair.Definition.Id, id, DateTimeOffset.Now,
                new(global::SyncShark.Cli.Shared.RunEventKind.Effect, "Upload", id, "", "Remote")) { RecordStart = 0, RecordEnd = 1 }, null, pair.Definition.Name));
            var next = q with { Action = ActivityRead.Older, Growth = null,
                Anchor = ids.Select(id => new HistoryKey(pair.Definition.Id, id, 0, 1)).ToArray(),
                Positions = ids.Select(id => new HistoryPosition(pair.Definition.Id, id, 1, 0, 1, Current: id == log)).ToArray() };
            return Task.FromResult(new ApiResult(ApiResult.Ok, new ActivityPage(rows.ToArray(), next, false)));
        };
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        shell.WindowShown(true);
        var home = shell.SelectedNavigation;
        var activity = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        shell.SelectedNavigation = activity;
        Assert.Equal("first",Assert.Single(shell.Runs.Runs).Line.Log);
        shell.SelectedNavigation = home;
        logs.Add("second");
        pair = pair with { CurrentLog = "second" };
        await shell.RefreshAsync();
        shell.SelectedNavigation = activity;
        Assert.Equal([ActivityRead.Open,ActivityRead.Open],reader.ActivityCalls.Select(q=>q.Action));
        Assert.Equal(["first","second"],reads);
        Assert.Equal(["first","second"],shell.Runs.Runs.Select(row => row.Line.Log).Order());
        Assert.False(shell.Runs.Snapshot);
    }

    /// <summary>Home history is read only while Home is visible.</summary>
    [Fact]
    public async Task Tray_start_reads_no_Home_history_and_leaving_Home_cancels_a_pending_count()
    {
        var host=TestHost.CreateHost(); var reader=new TestHostProxy(host);
        using var shell=new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync(); var entry=shell.SelectedNavigation!;
        var home=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(entry.ViewModel);
        var page=new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started=new List<CancellationToken>();
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(home.Progress) && home.Progress.Length==0) finished.TrySetResult(); };
        reader.ReadPageHook=(_,ct)=>{started.Add(ct);return page.Task.WaitAsync(ct);};
        home.PreviewCapacity=1; Assert.Empty(started); Assert.Equal(0,reader.HistoryReads); shell.WindowShown(true);
        var leaving=Assert.Single(started); var solo=new List<bool>(); reader.ActivityRequestHook=(q,ct)=>{solo.Add(leaving.IsCancellationRequested);return host.Call(HostMethods.For<ActivityRequest>(),q,ct);};
        shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
        Assert.True(leaving.IsCancellationRequested);
        Assert.Empty(solo);
        reader.ActivityRequestHook=null;
        await shell.RefreshAsync(); shell.SelectedNavigation=entry;
        Assert.False(started[^1].IsCancellationRequested);
        page.SetResult(new(ApiResult.Ok,new LinePage([new(DateTimeOffset.Now,new(global::SyncShark.Cli.Shared.RunEventKind.Effect,"Upload","entry","","Remote"))],1,null)));
        await finished.Task; Assert.True(home.Counts[0].Count>0);
    }

    [Fact]
    public async Task The_first_status_read_fills_both_screens_and_leaves_connecting()
    {
        var (_, shell) = Create();

        await shell.LoadAsync();

        Assert.False(shell.IsConnecting);
        Assert.False(shell.ShowConnectionPanel);
        Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        Assert.Equal(4, shell.PairsPage.Pairs.Count());
        Assert.Equal(6, shell.Navigation.Count);
        Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel>(shell.Navigation[3].ViewModel);
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task The_sidebar_switches_between_the_two_screens()
    {
        var (_, shell) = Create();
        await shell.LoadAsync();

        shell.SelectedNavigation = shell.Navigation.Single(entry => entry.ViewModel == shell.Runs);

        Assert.IsType<RunsViewModel>(shell.CurrentViewModel);
        Assert.Same(shell.Runs, shell.SelectedNavigation!.ViewModel);
    }

    [Fact]
    public async Task A_confirmed_absent_host_shows_the_start_panel_and_clears_pairs()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.NotRunning);

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal("Sync Shark Isn't Running", shell.ConnectionTitle);
        Assert.True(shell.ShowStartButton);
        Assert.Empty(shell.Runs.PairOptions);
        Assert.False(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task Starting_the_host_returns_the_screens()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.NotRunning);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.False(shell.ShowConnectionPanel);
        Assert.Equal(4, shell.PairsPage.Pairs.Count());
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task A_startup_refusal_is_a_banner_and_the_tray_is_red()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.Ok,
            "The host refused startup: the state file is damaged.", true);

        await shell.LoadAsync();

        Assert.True(shell.HasBanner);
        Assert.Equal("The host refused startup: the state file is damaged.", shell.BannerText);
        Assert.Equal(TrayState.Refused, shell.Tray.State);
    }

    [Fact]
    public async Task An_incompatible_host_shows_the_plain_message_and_no_actions()
    {
        var (host, shell) = Create();
        host.SetCompatibility(HostCompatibility.Incompatible, "Version mismatch.");

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal("Sync Shark Can't Be Used by This Desktop", shell.ConnectionTitle);
        Assert.Equal("Version mismatch.", shell.ConnectionDetail);
        Assert.False(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task Confirmed_absence_sends_nothing_before_the_explicit_start()
    {
        var host = new FakeHostClient(FakeHostScenario.HostNotRunning);
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync(); Assert.Equal(0, host.Commands.Sends); Assert.True(shell.ShowStartButton);
        await shell.StartHostCommand.ExecuteAsync(); Assert.True(host.Commands.Present); Assert.True(shell.IsInteractionEnabled);
        Assert.Equal(2, host.Commands.Sends); // One account read and one warm Activity Open, only after the host is usable.
    }

    /// <summary>Accounts are read once at cold open and once each time the host becomes usable again, never on a plain reread.</summary>
    [Fact]
    public async Task Accounts_are_read_once_when_the_host_becomes_usable()
    {
        using var shell = CreateAccountShell(out var proxy, out var accounts);
        await shell.LoadAsync();
        Assert.Equal(1, accounts.Reads);
        await shell.RefreshAsync();
        Assert.Equal(1, accounts.Reads);
        proxy.StatusHook = _ => Task.FromResult<StatusRead>(new(new("ok"), new("fixture", ApiWire.Version, [], "starting", null, 0), []));
        await shell.RefreshAsync();
        Assert.False(shell.IsInteractionEnabled);
        proxy.StatusHook = null;
        await shell.RefreshAsync();
        Assert.True(shell.IsInteractionEnabled);
        Assert.Equal(2, accounts.Reads);
    }

    /// <summary>A held account read never holds the status loop: a later status still applies at once.</summary>
    [Fact]
    public async Task A_held_account_read_does_not_hold_a_later_status()
    {
        using var shell = CreateAccountShell(out var proxy, out var accounts);
        await shell.LoadAsync();
        var ready = await proxy.Inner.GetStatusAsync(CancellationToken.None);
        StatusRead starting = new(new("ok"), new("fixture", ApiWire.Version, [], "starting", null, 0), []);
        proxy.StatusHook = _ => Task.FromResult(starting);
        await shell.RefreshAsync();
        var hold = accounts.HoldNext();
        proxy.StatusHook = _ => Task.FromResult(ready);
        var usable = shell.RefreshAsync();
        proxy.StatusHook = _ => Task.FromResult(starting);
        var later = shell.RefreshAsync();
        Assert.True(later.IsCompleted);
        Assert.False(shell.IsInteractionEnabled);
        hold.SetResult(); await usable; await later;
    }

    /// <summary>Connections opens while Dropbox still answers, and the next page opens on the first click.</summary>
    [Fact]
    public async Task A_held_account_read_does_not_hold_navigation()
    {
        using var shell = CreateAccountShell(out _, out var accounts);
        await shell.LoadAsync();
        var hold = accounts.HoldNext();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Accounts);
        Assert.Same(shell.Accounts, shell.CurrentViewModel);
        Assert.True(shell.Accounts.Reading);
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        Assert.Same(shell.Runs, shell.CurrentViewModel);
        hold.SetResult();
    }

    /// <summary>Activity, Notices and the tray list take their page length from the settings the app has loaded.</summary>
    [Fact]
    public async Task Pages_are_as_long_as_the_loaded_settings_say()
    {
        var host = TestHost.CreateHost();
        var commands = new ReleasedCommandHost([TestHost.Pair("a","Pair A",@"C:\A","/A","account"), TestHost.Pair("b","Pair B",@"C:\B","/B","account")]);
        commands.Items("a").Add(TestHost.Notice("Busy","one.txt",null)); commands.Items("b").Add(TestHost.Notice("Busy","two.txt",null));
        var settings = global::SyncShark.Core.Contracts.SettingsParser.Load() with { StoragePageSize = 1, LogRetentionDays = 3 };
        using var runs = new Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel(new SynchronousDispatcher(),host, new RecordingExternalActions(), settings: settings) { Show = "AllActivity", Period = "ThirtyDays" };
        await runs.ApplyPairsAsync(host.Pairs,true,requestedPair: TestHost.DesignPairId);
        Assert.Single(runs.Runs); Assert.Equal(3,runs.RetentionDays);
        var notices = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(commands,new RecordingDialogService(), new RecordingExternalActions(), settings: settings);
        notices.Refresh(); await notices.Load;
        Assert.Single(notices.ActivityRows); Assert.True(notices.MorePages);
        // The notices that Home and the tray show, too.
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),commands,settings: settings);
        foreach (var preview in new[] { shell.Navigation.Select(n => n.ViewModel).OfType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>().Single().Notices, shell.Tray.Notices! })
            Assert.Equal(1,preview.PageLength);
        using var tray = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(host,new SynchronousDispatcher(),host,() => {},_ => Task.CompletedTask,() => {}, new RecordingDialogService(), new RecordingExternalActions(), settings: settings) { Show = "AllActivity", Period = "ThirtyDays" };
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host),false,true); tray.SetFeedOpen(true);
        Assert.Single(tray.Activity.Cast<object>());
    }

    /// <summary>A replacement row with the same count needs one page read, not a replay of the lost click.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_usable_snapshot_reconciles_Notices_once_with_or_without_a_painted_drop(bool lostReply)
    {
        using var shell = CreateAccountShell(out var proxy, out var accounts);
        var host = (FakeHostClient)proxy.Inner;
        var id = host.Commands.Pairs.First().Definition.Id;
        var rows = host.Commands.Items(id);
        rows.Clear();
        rows.Add(TestHost.Notice("Busy", "old.txt", null));
        await shell.LoadAsync();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel);
        var notices = Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel>(shell.CurrentViewModel);
        notices.SelectedPairId=id; await notices.Load;
        Assert.Equal("old.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        var before = accounts.NoticePages;
        if (!lostReply) {
            proxy.StatusHook = _ => Task.FromResult(StatusRead.Installing);
            await shell.RefreshAsync();
        }
        var discovery = new TaskCompletionSource<StatusRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.StatusHook = _ => discovery.Task;
        var recovery = shell.RefreshAsync();
        if (lostReply) {
            await notices.Ignore.ExecuteAsync(notices.Choices);
            Assert.Equal(1, accounts.Sends);
            host.Commands.Present = true;
        }
        Assert.Equal(before, accounts.NoticePages);
        rows[0] = TestHost.Notice("Busy", "replacement.txt", null);
        discovery.SetResult(await host.GetStatusAsync(default));
        await recovery;
        await notices.Load;
        Assert.Equal("replacement.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        await shell.RefreshAsync();
        await notices.Load;
        Assert.Equal(before + 1, accounts.NoticePages);
        Assert.Equal(lostReply ? 1 : 0, accounts.Sends);
    }

    private static ShellViewModel CreateAccountShell(out TestHostProxy proxy, out AccountReads accounts)
    {
        var host = TestHost.CreateHost();
        proxy = new TestHostProxy(host);
        accounts = new AccountReads(host.Commands);
        return new ShellViewModel(proxy, new SynchronousDispatcher(),
            new RecordingDialogService(), new RecordingExternalActions(), accounts);
    }

    // Counts account reads; a held read takes its reply at once and returns it only when its gate opens.
    private sealed class AccountReads(ReleasedCommandHost inner) : IStructuredHost
    {
        private readonly Queue<TaskCompletionSource> holds = new();
        public int Reads { get; private set; }
        internal int NoticePages { get; private set; }
        internal int Sends { get; private set; }
        /// <summary>Drop the original host before discovery returns; count attempts independently of reads.</summary>
        public Func<string, object, CancellationToken, Task<ApiResult>> BindNoticeAction() =>
            (_, _, _) => { Sends++; inner.Present = false; return Task.FromResult(new ApiResult(ApiResult.Unknown)); };
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public TaskCompletionSource HoldNext() { var gate = new TaskCompletionSource(); holds.Enqueue(gate); return gate; }
        public Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement, Task> output, CancellationToken ct) => inner.StreamAsync(method, input, output, ct);
        public async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is ItemList { GroupBy: null, After: null }) NoticePages++;
            var reply = await inner.Call(method, input, ct);
            if (input is AccountList) { Reads++; if (holds.TryDequeue(out var gate)) await gate.Task; }
            return reply;
        }
    }

    private static (FakeHostClient Host, ShellViewModel Shell) Create()
    {
        var host = TestHost.CreateHost();
        var shell = new ShellViewModel(host, new SynchronousDispatcher(),
            new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        return (host, shell);
    }
}
