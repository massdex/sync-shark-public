using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeTargetTests
{
    [Fact]
    public async Task Every_notice_is_its_own_row_with_its_actions_and_the_counts_live_in_the_filter()
    {
        var (vm,host) = await Open();
        host.Sent.Clear(); vm.Refresh(); await vm.Load;
        // The reason summary for the filter, then one page of the list, not the whole list.
        Assert.Equal([(ItemList.ByReason,null),(null,null)],host.Sent.OfType<ItemList>().Select(q => (q.GroupBy,q.Group)));
        Assert.Equal(["Open in another app (4)","Invalid name (1)","Appeared on this PC (1)"],vm.Choices.Reasons.Select(c => c.Label));
        Assert.Equal(["a/1","a/2"],Paths(vm)); Assert.True(vm.MorePages);
        var inUse = vm.ActivityRows.First().Target;
        Assert.True(vm.Retry.CanExecute(inUse)); Assert.True(vm.Exclude.CanExecute(inUse));
        vm.Search = "2"; await vm.Load; Assert.Equal(["a/2"],Paths(vm)); vm.Search = ""; await vm.Load;
        await vm.NextPage.ExecuteAsync(null); await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm));
        await vm.NextPage.ExecuteAsync(null); await vm.Load;
        Assert.Equal(["d","n:"],Paths(vm)); Assert.False(vm.MorePages); Assert.False(vm.NextPage.CanExecute(null));
        // A new page starts unfiltered on its first page.
        var fresh = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions());
        fresh.Refresh(); await fresh.Load;
        Assert.False(fresh.FilterActive); Assert.Equal(["a/1","a/2"],Paths(fresh));
    }

    /// <summary>For every filter choice an action on the set sends the chosen summaries of every pair, each once. No reason of the host has the code of a
    /// character; the row whose reason is ":" stands for that collision.</summary>
    [Theory]
    [InlineData(null, null, "p reason :|p reason FailLocalInUse|p reason FailNameForbidden|q reason FailLocalInUse|q reason FailNameForbidden")]
    [InlineData("Open in another app", null, "p reason FailLocalInUse|q reason FailLocalInUse")]
    [InlineData("Collision", null, "p reason :")]
    [InlineData("Invalid name", "\u201C:\u201D", "p character :|q character :")]
    [InlineData("Invalid name", "\u201C?\u201D", "q character ?")]
    public async Task A_set_action_reaches_each_chosen_summary_once(string? reason, string? part, string reached)
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair P",@"C:\P","/P","account"),TestHost.Pair("q","Pair Q",@"C:\Q","/Q","account")]);
        void Add(string pair,string path,string code) => inner.Items(pair).Add((new(path,code,code == ":" ? "Collision" : code,Actions:["ignore"]),false));
        Add("p","a","FailLocalInUse"); Add("p","n:","FailNameForbidden"); Add("p","x",":");
        Add("q","b","FailLocalInUse"); Add("q","m:","FailNameForbidden"); Add("q","q?","FailNameForbidden");
        var host = new PagedHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        if (reason != null) await Choose(vm,reason);
        if (part != null) { vm.Choices.Characters.Single(c => c.Label.StartsWith(part,StringComparison.Ordinal)).Selected = true; await vm.Load; }
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(reached.Split('|'),host.Batches.Select(q => $"{q.Pair} {q.GroupBy} {q.Group}").Order(StringComparer.Ordinal));
    }

    /// <summary>One pair that cannot be read leaves the notices of the others on the page, with the reason; alone it keeps what was shown.</summary>
    [Fact]
    public async Task One_unread_pair_does_not_hide_the_notices_of_the_others()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair P",@"C:\P","/P","account"),TestHost.Pair("q","Pair Q",@"C:\Q","/Q","account")]);
        foreach (var (pair,path) in new[] { ("p","a"), ("q","b") }) inner.Items(pair).Add((new(path,"FailLocalInUse","In use",Actions:["ignore"]),false));
        var host = new PagedHost(inner) { Unread = "p" };
        var vm = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        Assert.Equal(["b"],Paths(vm)); Assert.NotNull(vm.ReadError); Assert.False(vm.Ignore.CanExecute(vm.Choices)); // As before, no action while a part is unread.
        host.Unread = null; vm.Refresh(); await vm.Load; Assert.Equal(["a","b"],Paths(vm)); Assert.Null(vm.ReadError);
        vm.SelectedPairId = "p"; await vm.Load; host.Unread = "p"; vm.Refresh(); await vm.Load;
        Assert.Equal(["a"],Paths(vm)); Assert.NotNull(vm.ReadError);
    }

    [Fact]
    public async Task A_chosen_reason_lists_its_rows_and_set_actions_walk_every_page_of_it()
    {
        var (vm,host) = await Open();
        // Unfiltered, no action is offered on every notice of this set.
        Assert.False(vm.Retry.CanExecute(vm.Choices)); Assert.False(vm.Ignore.CanExecute(vm.Choices));
        await Choose(vm,"Open in another app");
        Assert.True(vm.FilterActive); Assert.Equal(["a/1","a/2"],Paths(vm));
        Assert.Equal(("reason","FailLocalInUse"),(host.Sent.OfType<ItemList>().Last().GroupBy,host.Sent.OfType<ItemList>().Last().Group));
        await vm.NextPage.ExecuteAsync(null); await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm)); Assert.False(vm.MorePages);

        // Retry all: one call per page, starting before the first row even from page two.
        host.Sent.Clear();
        Assert.Equal("Retry All 4",vm.SetActions.Single(a => a.Run == vm.Retry).Label); Assert.True(vm.Retry.CanExecute(vm.Choices));
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Targets);
        Assert.Equal([null,"A/2"],host.Batches.Select(q => q.After));
        Assert.All(host.Batches,q => Assert.Equal(("p","notices","reason","FailLocalInUse"),(q.Pair,q.View,q.GroupBy,q.Group)));
        Assert.Equal(1,host.Bindings); Assert.Empty(host.Sent.OfType<ItemPath>());
        Assert.Equal(["a/1","a/2"],Paths(vm)); Assert.Equal("4 queued for retry · 6 current notices",vm.ActionText);

        // Unticking the chosen reason shows every notice again.
        vm.Choices.Reasons.Single(c => c.Selected).Selected = false; await vm.Load;
        Assert.False(vm.FilterActive); Assert.Equal(["a/1","a/2"],Paths(vm));
        await Choose(vm,"Appeared on this PC");
        var appeared = vm.ActivityRows.Single().Target;
        Assert.True(vm.SyncAgain.CanExecute(appeared)); Assert.True(vm.KeepNotSynced.CanExecute(appeared)); Assert.False(vm.Retry.CanExecute(appeared));
    }

    [Fact]
    public async Task The_characters_are_offered_when_the_chosen_names_hold_more_than_one()
    {
        var (vm,host) = await Open();
        host.Inner.Items("p").Add((new("q?","FailNameForbidden","Name.",Actions:["rename","swap","ignore"]),false));
        vm.Refresh(); await vm.Load;
        Assert.False(vm.Choices.HasCharacters);
        await Choose(vm,"Invalid name");
        Assert.True(vm.Choices.HasCharacters);
        Assert.Equal(["n:","q?"],Paths(vm));
        vm.Choices.Characters.Single(c => c.Label.StartsWith("\u201C?\u201D",StringComparison.Ordinal)).Selected = true; await vm.Load;
        Assert.Equal(["q?"],Paths(vm));
        Assert.Equal(("character","?"),(host.Sent.OfType<ItemList>().Last().GroupBy,host.Sent.OfType<ItemList>().Last().Group));
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["q?"],host.Targets); Assert.Equal(ItemList.ByCharacter,Assert.Single(host.Batches).GroupBy);
        Assert.Equal("1 notice ignored. You can find it under Filters, Show, Ignored notices. · 6 current notices",vm.ActionText);
    }

    [Fact]
    public async Task A_newer_search_cancels_the_read_it_replaces()
    {
        var (vm,host) = await Open();
        await Choose(vm,"Open in another app");
        host.Reads.Clear(); host.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Search = "a"; var first = vm.Load;
        vm.Search = "b"; var second = vm.Load;
        host.Hold.SetResult(); await Task.WhenAll(first,second);
        // The replaced read is cancelled before or while it is sent; only the newer one is answered.
        Assert.Single(host.Reads,t => !t.IsCancellationRequested);
        Assert.Equal(["b/3","b/4"],Paths(vm)); Assert.Null(vm.ReadError);
    }

    [Fact]
    public async Task A_page_read_after_a_failed_one_clears_the_failure()
    {
        var (vm,host) = await Open();
        await Choose(vm,"Open in another app");
        host.Fail = true; await vm.NextPage.ExecuteAsync(null); await vm.Load;
        Assert.NotNull(vm.ReadError); Assert.Equal(["a/1","a/2"],Paths(vm));
        host.Fail = false; await vm.NextPage.ExecuteAsync(null); await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm)); Assert.Null(vm.ReadError);
    }

    [Fact]
    public async Task A_filter_change_during_a_set_action_does_not_change_the_set_it_walks()
    {
        var (vm,host) = await Open();
        await Choose(vm,"Open in another app");
        var first = new TaskCompletionSource<ApiResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Batch = _ => first.Task;
        var pending = vm.Retry.ExecuteAsync(vm.Choices);
        Assert.True(vm.IsApplying); Assert.Equal("Retry in progress… · 6 current notices",vm.ActionText);
        Assert.False(vm.Ignore.CanExecute(vm.Choices)); Assert.False(vm.Ignore.CanExecute(vm.ActivityRows.First().Target));
        vm.Search = "b";
        first.SetResult(null); await pending;
        // The walk ends with a refresh whose reads still add to Sent; wait for it before reading Sent.
        await vm.Load;
        Assert.Equal(["FailLocalInUse","FailLocalInUse"],host.Batches.Select(q => q.Group));
        Assert.All(host.Batches,q => Assert.Null(q.Search)); Assert.Equal(["b/3","b/4"],Paths(vm));
        Assert.Null(vm.ActionText);
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Targets);
    }

    [Fact]
    public async Task Search_narrows_the_counts_and_every_set_action_like_the_list()
    {
        var (vm,host) = await Open();
        // A reason and a search: the list, the count and Retry all keep to the matching rows of the reason.
        await Choose(vm,"Open in another app");
        vm.Search = "b"; await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm)); Assert.Equal("Retry All 2",vm.SetActions.Single(a => a.Run == vm.Retry).Label);
        host.Sent.Clear();
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["b/3","b/4"],host.Targets);
        Assert.All(host.Sent.OfType<ItemList>(),q => Assert.Equal("b",q.Search));

        // No reason: a search that leaves out the rows without Retry offers it; Ignore all walks both pages of matching rows while it hides them.
        vm.Choices.Reasons.Single(c => c.Selected).Selected = false; await vm.Load;
        vm.Search = "/"; await vm.Load;
        Assert.Equal(["a/1","a/2"],Paths(vm)); Assert.True(vm.MorePages);
        Assert.Equal(["Open in another app (4)"],vm.Choices.Reasons.Select(c => c.Label));
        Assert.True(vm.Retry.CanExecute(vm.Choices)); Assert.Equal("Ignore 4 Notices",vm.SetActions.Single(a => a.Run == vm.Ignore).Label);
        host.Sent.Clear();
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Targets.Skip(2));
        Assert.Empty(host.Sent.OfType<SetIgnored>()); Assert.Equal("4 notices ignored. You can find them under Filters, Show, Ignored notices. · 2 current notices",vm.ActionText);
        Assert.All(host.Inner.Items("p").Take(4),n => Assert.True(n.Hidden));
        Assert.All(host.Sent.OfType<ItemList>(),q => Assert.Equal("/",q.Search));
        Assert.All(host.Inner.Items("p").Where(n => n.Item.Path is "n:" or "d"),n => Assert.False(n.Hidden));
    }

    /// <summary>With one match, the button and the message speak of one notice.</summary>
    [Fact]
    public async Task Ignoring_the_only_match_speaks_of_one_notice()
    {
        var (vm,_) = await Open();
        vm.Search = "a/1"; await vm.Load;
        Assert.Equal("Ignore Notice",vm.SetActions.Single(a => a.Run == vm.Ignore).Label);
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.StartsWith("1 notice ignored. You can find it under Filters, Show, Ignored notices. · ",vm.ActionText);
        vm.Ignored = true; await vm.Load;
        Assert.Equal("Unhide All 1",vm.SetActions.Single(a => a.Run == vm.Restore).Label);
    }

    [Fact]
    public async Task A_search_with_no_match_keeps_the_chosen_reason_for_the_search_after_it()
    {
        var (vm,_) = await Open();
        await Choose(vm,"Open in another app");
        // Typing through a string no row matches: the reason stays chosen with no rows, count 0 and no set action.
        vm.Search = "bz"; await vm.Load;
        Assert.Empty(vm.ActivityRows); Assert.True(vm.FilterActive);
        Assert.Equal("Open in another app (0)",vm.Choices.Reasons.Single(c => c.Selected).Label);
        Assert.False(vm.Retry.CanExecute(vm.Choices)); Assert.False(vm.Ignore.CanExecute(vm.Choices)); Assert.False(vm.Exclude.CanExecute(vm.Choices));
        vm.Search = "b"; await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm)); Assert.Equal("Retry All 2",vm.SetActions.Single(a => a.Run == vm.Retry).Label); Assert.True(vm.Retry.CanExecute(vm.Choices));
        // Still clearable: unticking it shows every match of the search.
        vm.Choices.Reasons.Single(c => c.Selected).Selected = false; await vm.Load;
        Assert.DoesNotContain(vm.Choices.Reasons,c => c.Selected);
    }

    [Fact]
    public async Task A_search_matching_only_other_reasons_or_characters_shows_no_rows_and_no_set_action()
    {
        var (vm,host) = await Open();
        await Choose(vm,"Open in another app");
        vm.Search = "d"; await vm.Load;
        Assert.Empty(vm.ActivityRows); Assert.Equal("Open in another app (0)",vm.Choices.Reasons.Single(c => c.Selected).Label);
        foreach (var action in new[] { vm.Retry, vm.Ignore, vm.Exclude, vm.SyncAgain, vm.KeepNotSynced, vm.KeepDropboxOnly, vm.Rename, vm.Swap })
            Assert.False(action.CanExecute(vm.Choices));

        vm.Search = ""; await vm.Load; vm.Choices.Reasons.Single(c => c.Selected).Selected = false; await vm.Load;
        host.Inner.Items("p").Add((new("q?","FailNameForbidden","Name.",Actions:["rename","swap","ignore"]),false));
        await Choose(vm,"Invalid name");
        vm.Choices.Characters.Single(c => c.Label.StartsWith("\u201C:\u201D",StringComparison.Ordinal)).Selected = true; await vm.Load;
        vm.Search = "q"; await vm.Load;
        Assert.Empty(vm.ActivityRows);
        Assert.StartsWith("\u201C:\u201D",vm.Choices.Characters.Single(c => c.Selected).Label,StringComparison.Ordinal);
        Assert.False(vm.Swap.CanExecute(vm.Choices)); Assert.False(vm.Rename.CanExecute(vm.Choices)); Assert.False(vm.Ignore.CanExecute(vm.Choices));
    }

    [Fact]
    public async Task A_set_action_waits_for_the_summary_of_the_current_filter()
    {
        var (vm,host) = await Open();
        await Choose(vm,"Open in another app");
        Assert.True(vm.Retry.CanExecute(vm.Choices));
        host.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Search = "b";
        Assert.False(vm.Retry.CanExecute(vm.Choices));
        host.Hold.SetResult(); host.Hold = null; await vm.Load;
        Assert.True(vm.Retry.CanExecute(vm.Choices));
        host.Fail = true; vm.Search = "a"; await vm.Load;
        Assert.NotNull(vm.ReadError); Assert.False(vm.Retry.CanExecute(vm.Choices));
    }

    [Fact]
    public async Task The_pair_notice_is_listed_once_on_the_unfiltered_first_page()
    {
        var (vm,host) = await Open();
        host.Inner.Items("p").Insert(0,(new ItemInfo(null,"PairPaused","Paused."),false));
        vm.Refresh(); await vm.Load;
        Assert.Null(vm.ActivityRows[0].Target.Item.Path); Assert.Equal(["a/1"],Paths(vm).Skip(1));
        Assert.Single(vm.Choices.Reasons,c => c.Label.StartsWith("Paused",StringComparison.Ordinal)); // It counts beside the reasons of the items.
        vm.Search = "a"; await vm.Load;
        Assert.DoesNotContain(vm.ActivityRows,r => r.Target.Item.Path == null);
    }

    /// <summary>Two batches make progress while unrelated notices change the total.</summary>
    [Fact]
    public async Task Acknowledged_retry_advances_independently_of_the_pairs_live_open_count()
    {
        var (vm,host) = await Open(); await Choose(vm,"Open in another app");
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ApiResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Batch = q => { if (q.After == null) return Task.FromResult<ApiResult?>(null); second.SetResult(); return release.Task; };
        var action = vm.Retry.ExecuteAsync(vm.Choices);
        await Task.WhenAny(second.Task,action); Assert.True(second.Task.IsCompleted);
        Assert.Equal("2 queued for retry · 6 current notices",vm.ActionText);
        var read = vm.Load; host.Inner.Items("p").Add(TestHost.Notice("Another notice","extra",null));
        vm.ApplyPairs(true); Assert.Same(read,vm.Load); Assert.Equal("2 queued for retry · 7 current notices",vm.ActionText);
        release.SetResult(null); await action; await vm.Load;
        Assert.Equal("4 queued for retry · 7 current notices",vm.ActionText);
        host.Inner.Items("p").RemoveAt(6); vm.ApplyPairs(true); await vm.Load;
        Assert.Equal("4 queued for retry · 6 current notices",vm.ActionText);
    }

    /// <summary>Loss can be observed before or after the next usable snapshot.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Reattachment_reads_page_one_once_even_if_the_total_did_not_change(bool recoveredFirst)
    {
        var (vm,host) = await Open(); await Choose(vm,"Open in another app");
        await vm.NextPage.ExecuteAsync(); await vm.Load; host.Sent.Clear();
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<ApiResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Batch = _ => { host.Inner.Present = false; lost.SetResult(); return finish.Task; };
        var action = vm.Ignore.ExecuteAsync(vm.Choices);
        await Task.WhenAny(lost.Task,action); Assert.True(lost.Task.IsCompleted);
        var items = host.Inner.Items("p"); items[0] = (items[0].Item with { Path = "a/0" },false);
        void Recover() { host.Inner.Present = true; vm.ApplyPairs(true); }
        if (recoveredFirst) Recover();
        Assert.Empty(host.Sent); finish.SetResult(new(ApiResult.Unknown)); await action;
        if (!recoveredFirst) { Assert.Empty(host.Sent); Recover(); }
        await vm.Load; vm.ApplyPairs(true); await vm.Load;
        Assert.Equal(["a/0","a/2"],Paths(vm)); Assert.Single(host.Batches);
        Assert.Single(host.Sent.OfType<ItemList>(),q => q.Group != null);
        Assert.Contains("last changes may have been saved",vm.ActionText); Assert.DoesNotContain("0 notices ignored",vm.ActionText);
    }

    /// <summary>The first refusal ends the entire click, not just a group.</summary>
    [Theory]
    [InlineData(ApiResult.Stale,null,"Sync Shark did not complete the change.")]
    [InlineData(ApiResult.Invalid,null,"Sync Shark did not complete the change.")]
    [InlineData(ApiResult.Unsupported,null,"Sync Shark did not complete the change.")]
    [InlineData(ApiResult.Failed,null,"Sync Shark did not complete the change.")]
    [InlineData(ApiResult.Refused,null,"Sync Shark did not complete the change.")]
    [InlineData(ApiResult.Unrepresentable,null,"Sync Shark did not complete the change.")]
    [InlineData(ApiResult.NotReady,null,"Sync Shark did not complete the change.")]
    [InlineData(ApiResult.Unavailable,null,"Sync Shark is unavailable")]
    [InlineData(ApiResult.Refused,"Folder changed.","Folder changed.")]
    public async Task A_replacement_stops_all_remaining_groups_and_keeps_the_acknowledged_prefix(string status,string? reason,string expected)
    {
        var (vm,host) = await Open(); host.Inner.Items("p").RemoveAt(5); vm.Refresh(); await vm.Load;
        host.Batch = q => Task.FromResult<ApiResult?>(q.After == null ? null : new(status,Reason:reason));
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(1,host.Bindings); Assert.Equal(2,host.Batches.Count); Assert.Equal(["a/1","a/2"],host.Targets);
        Assert.Equal($"2 notices ignored. You can find them under Filters, Show, Ignored notices. · Stopped before sending the rest: {expected} · 3 current notices",vm.ActionText);
    }

    /// <summary>A hidden page waits for navigation; a null Home count never becomes a synthetic zero.</summary>
    [Fact]
    public async Task Hidden_settlement_defers_the_read_and_missing_counts_are_omitted()
    {
        var (page,host) = await Open(); var snapshot = new StatusPairsHost(host.Inner);
        snapshot.Set(page.Pair! with { Notices = null });
        bool shown = true;
        var vm = new NoticesViewModel(snapshot,new RecordingDialogService(), new RecordingExternalActions()) { IsShown = () => shown };
        vm.SelectedPairId="p"; await vm.Load; await Choose(vm,"Open in another app");
        var prior = vm.Load; shown = false;
        await vm.Ignore.ExecuteAsync(vm.Choices); vm.ApplyPairs(false);
        Assert.Same(prior,vm.Load); Assert.Equal("4 notices ignored. You can find them under Filters, Show, Ignored notices.",vm.ActionText);
        shown = true; vm.Refresh(); await vm.Load;
        Assert.Empty(vm.ActivityRows); Assert.Equal("4 notices ignored. You can find them under Filters, Show, Ignored notices.",vm.ActionText);
    }

    /// <summary>A malformed continuation is not authority to submit the same target twice.</summary>
    [Fact]
    public async Task A_repeated_page_key_stops_without_losing_earlier_acknowledgements()
    {
        var (vm,host) = await Open(); await Choose(vm,"Open in another app");
        host.Batch = q => Task.FromResult<ApiResult?>(q.After == null ? null : new(ApiResult.Ok,
            new NoticeActionResult(new Dictionary<string,long> { [NoticeActionResult.Done] = 2 },null,q.After)));
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(2,host.Batches.Count); Assert.StartsWith("2 queued for retry",vm.ActionText);
        Assert.Contains("last changes may have been saved",vm.ActionText);
    }

    /// <summary>Next page and Retry leave one line each; a read by the page leaves none.</summary>
    [Fact]
    public async Task A_press_that_reads_notices_leaves_one_line()
    {
        var (vm,_) = await Open();
        await FailureLog.Presses(() => { vm.Refresh(); return vm.Load; });
        await FailureLog.Presses(() => vm.NextPage.ExecuteAsync(), nameof(ClientKey.NoticeNextPage));
        await FailureLog.Presses(async () => { await vm.RefreshRead.ExecuteAsync(); await vm.Load; }, nameof(ClientKey.Retry));
    }

    private static async Task<(NoticesViewModel Vm,PagedHost Host)> Open()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a/1", "a/2", "b/3", "b/4" })
            inner.Items("p").Add((new(name,"FailLocalInUse","In use.",Actions:["retry","exclude","ignore"]),false));
        inner.Items("p").Add((new("n:","FailNameForbidden","Name.",Actions:["ignore"]),false));
        inner.Items("p").Add((new("d","InfoAppearedOnPc","Appeared.",Actions:["syncAgain","keepNotSynced"]),false));
        var host = new PagedHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions()) { IsShown = () => inner.Present };
        vm.SelectedPairId="p"; await vm.Load;
        return (vm,host);
    }
    private static string[] Paths(NoticesViewModel vm) => [.. vm.ActivityRows.Select(r => r.Target.Item.Path!)];
    private static async Task Choose(NoticesViewModel vm,string label) { vm.Choices.Reasons.Single(c => c.Label.StartsWith(label,StringComparison.Ordinal)).Selected = true; await vm.Load; }

    /// <summary>Identical paths on different pairs keep separate actions, summaries and page cursors.</summary>
    [Fact]
    public async Task All_pairs_keep_the_owner_of_each_notice_and_batch()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("a","Pair A",@"C:\A","/A","account"),TestHost.Pair("b","Pair B",@"C:\B","/B","account")]);
        foreach (var path in new[] { "first", "same", "third" }) inner.Items("a").Add(TestHost.Notice("Busy",path,null));
        inner.Items("b").Add(TestHost.Notice("Busy","same",null));
        var host = new PagedHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions());
        vm.Refresh();
        await vm.Load;
        Assert.Equal("Busy (4)",Assert.Single(vm.Choices.Reasons).Label);
        Assert.True(vm.MorePages); await vm.NextPage.ExecuteAsync(); await vm.Load;
        Assert.Equal([("a","third"),("b","same")],vm.ActivityRows.Select(r=>(r.Target.PairId,r.Target.Item.Path!)));
        vm.Search="same"; await vm.Load;
        Assert.Equal("Retry All 2",vm.SetActions.Single(a => a.Run == vm.Retry).Label);
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["a","b"],host.Batches.Select(q=>q.Pair));
        await vm.Ignore.ExecuteAsync(vm.ActivityRows.Last().Target); vm.ApplyPairs(true); await vm.Load; // The host's signal.
        Assert.Equal("a",Assert.Single(vm.ActivityRows).Target.PairId);
        Assert.True(Assert.Single(inner.Items("b")).Hidden);
        vm.Ignored=true; await vm.Load; Assert.Equal("b",Assert.Single(vm.ActivityRows).Target.PairId);
        await vm.Restore.ExecuteAsync(vm.ActivityRows.Single().Target); await vm.Load;
        vm.Ignored=false; await vm.Load;
        await vm.Mute.ExecuteAsync(vm.ActivityRows.Last().Target); vm.ApplyPairs(true); await vm.Load;
        Assert.Equal("a",Assert.Single(vm.ActivityRows).Target.PairId);
        vm.Ignored=true; await vm.Load; Assert.Equal("b",Assert.Single(vm.ActivityRows).Target.PairId);
        vm.SelectedPairId="a"; await vm.Load; Assert.Empty(vm.ActivityRows);
    }

    /// <summary>Running, stopped, paused, held and restored pairs in one set: the number on the button, the notices sent and the rows with Retry are the same.</summary>
    [Fact]
    public async Task Retry_counts_sends_and_enables_only_what_its_pairs_can_run()
    {
        PairInfo Pair(string id) => TestHost.Pair(id,"Pair "+id,@"C:\"+id,"/"+id,"account");
        PairInfo paused = Pair("c"), restored = Pair("e");
        paused = paused with { Running = false, Definition = paused.Definition with { Rules = paused.Definition.Rules with { Paused = true } } };
        restored = restored with { Running = false, Definition = restored.Definition with { LastError = nameof(global::SyncShark.Core.Contracts.TextKey.FailDriveRestored) } };
        var inner = new ReleasedCommandHost([Pair("a"),Pair("b") with { Running = false },paused,Pair("d") with { Running = false, HoldReason = "Waiting for Wi-Fi" },restored]);
        foreach (var path in new[] { "a/1", "a/2", "a/3", "b/1", "b/2", "c/1", "d/1", "e/1" })
            inner.Items(path[..1]).Add((new(path,"FailLocalInUse","In use.",Actions:["retry","ignore"]),false));
        var host = new PagedHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        var button = vm.SetActions.Single(a => a.Run == vm.Retry);
        var rows = vm.ActivityRows.ToList();
        while (vm.MorePages) { await vm.NextPage.ExecuteAsync(); await vm.Load; rows.AddRange(vm.ActivityRows); }
        Assert.Equal(8,rows.Count); Assert.All(rows,r => Assert.Equal(System.Windows.Visibility.Visible,r.RetryVisibility));
        string[] enabled = [.. rows.Where(r => vm.Retry.CanExecute(r.Target)).Select(r => r.Target.Item.Path!)];
        Assert.Equal(["a/1","a/2","a/3","b/1","b/2"],enabled);
        Assert.Equal("Retry All 5",button.Label); Assert.True(vm.Retry.CanExecute(vm.Choices)); Assert.False(button.Waits);
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(enabled,host.Targets); Assert.Equal(["a","a","b"],host.Batches.Select(q => q.Pair));

        // Only a pair that waits is left: Retry stays on the page and cannot be pressed; the other actions do not wait.
        foreach (var waiting in new[] { "c", "d", "e" }) {
            vm.SelectedPairId = waiting; await vm.Load;
            Assert.False(vm.Retry.CanExecute(vm.Choices)); Assert.True(button.Waits); Assert.Equal("Retry All 0",button.Label);
            Assert.True(vm.Ignore.CanExecute(vm.Choices)); Assert.False(vm.SetActions.Single(a => a.Run == vm.Ignore).Waits);
        }
    }

    /// <summary>A pause, a wait for the network and their ends reach the buttons with the host's signal alone.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Retry_follows_its_pair_without_a_click(bool pause)
    {
        var pair = TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account");
        var inner = new ReleasedCommandHost([pair]); inner.Items("p").Add((new("a","FailLocalInUse","In use.",Actions:["retry","ignore"]),false));
        var snapshot = new StatusPairsHost(inner); snapshot.Set(pair);
        var vm = new NoticesViewModel(snapshot,new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        var button = vm.SetActions.Single(a => a.Run == vm.Retry); var target = Assert.Single(vm.ActivityRows).Target;
        int asked = 0; var shown = new List<string?>();
        vm.Retry.CanExecuteChanged += (_,_) => asked++; button.PropertyChanged += (_,e) => shown.Add(e.PropertyName);
        async Task Signal(PairInfo now,bool runs) {
            asked = 0; shown.Clear(); snapshot.Set(now); vm.ApplyPairs(true); await vm.Load;
            Assert.True(asked > 0); Assert.Contains(nameof(button.Waits),shown); Assert.Contains(nameof(button.Label),shown);
            Assert.Equal(runs,vm.Retry.CanExecute(target)); Assert.Equal(runs,vm.Retry.CanExecute(vm.Choices)); Assert.Equal(!runs,button.Waits);
        }
        await Signal(pause ? pair with { Running = false, Definition = pair.Definition with { Rules = pair.Definition.Rules with { Paused = true } } }
            : pair with { Running = false, HoldReason = "Waiting for Wi-Fi" },false);
        await Signal(pair,true);
    }

    // Two rows per group page and per ungrouped page, so one group or the list spans pages, continued by path key as the host does; records every request and can hold, fail or watch group page reads.
    private sealed class PagedHost(ReleasedCommandHost inner) : ForwardingHost(inner), IStructuredHost
    {
        public ReleasedCommandHost Inner => Host;
        public List<object> Sent { get; } = [];
        public List<CancellationToken> Reads { get; } = [];
        public bool Fail { get; set; }
        /// <summary>The pair whose notices cannot be read.</summary>
        public string? Unread { get; set; }
        public TaskCompletionSource? Hold { get; set; }
        public int Bindings { get; private set; }
        public List<ItemList> Batches { get; } = [];
        public List<string?> Targets { get; } = [];
        public Func<ItemList,Task<ApiResult?>>? Batch { get; set; }
        public Func<string,object,CancellationToken,Task<ApiResult>> BindNoticeAction() {
            Bindings++;
            return async (method,input,ct) => {
                var query = Assert.IsType<ItemList>(input);
                Batches.Add(query);
                if (Batch != null && await Batch(query) is {} refusal) return refusal;
                var page = Assert.IsType<Page<ItemInfo>>((await Call(HostMethods.For<ItemList>(),query,ct)).Value);
                foreach (var item in page.Items) {
                    Targets.Add(item.Path);
                    if (method == HostMethods.ItemSetIgnored)
                        Assert.True((await Host.Call(method,new SetIgnored(query.Pair,item.Path!,query.View == ItemList.Notices,item.Code),ct)).IsOk());
                    else Assert.Equal(HostMethods.ItemRetry,method);
                }
                return new(ApiResult.Ok,new NoticeActionResult(new Dictionary<string,long> { [NoticeActionResult.Done] = page.Items.Count },null,page.Next));
            };
        }
        public override async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            lock (Sent) Sent.Add(input!);
            if (input is ItemList { Group: not null } read) {
                lock (Sent) Reads.Add(ct);
                if (Hold is {} hold) await hold.Task.WaitAsync(ct);
                if (Fail) return new(ApiResult.Unavailable);
            }
            if (input is ItemList asked && asked.Pair == Unread) return new(ApiResult.Unavailable);
            var reply = await Host.Call(method,input,ct);
            if (input is not ItemList q || q is { GroupBy: not null, Group: null } || reply.Value is not Page<ItemInfo> page) return reply;
            static string Key(ItemInfo item) => item.Path == null ? "" : PathNames.Key(item.Path);
            if (q.After != null && PathNames.Fold(q.After) != q.After) return new(ApiResult.Invalid);
            var rest = page.Items.Where(i => q.After == null || string.CompareOrdinal(Key(i),q.After) > 0).ToArray();
            return reply with { Value = new Page<ItemInfo>(rest.Take(2).ToArray(),rest.Length > 2 ? Key(rest[1]) : null) };
        }
    }

    [Fact]
    public async Task Delete_uses_the_explicit_pair_and_refused_version_not_the_selection()
    {
        var a = TestHost.Pair("a","Pair A",@"C:\one","/one","account");
        var b = TestHost.Pair("b","Pair B",@"C:\two","/two","account");
        var host = new ReleasedCommandHost([a,b]);
        var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions());
        var refused = TestHost.Notice("refused","same","old");
        host.Items("a").Add(refused);
        host.Items("b").Add(TestHost.Notice("replacement","same","new"));
        vm.ShowVisible(a); vm.Detail = vm.ToRow(a,refused.Item1,false);
        var target = new NoticeTarget("b","Pair B",refused.Item1,false);
        await vm.Delete.ExecuteAsync(target);
        Assert.Equal("old",Assert.Single(host.Items("a")).Item.Version);
        Assert.Equal("new",Assert.Single(host.Items("b")).Item.Version);
        var request=Assert.Single(dialogs.Confirmations); Assert.Contains("Pair B",request.Message);
        Assert.Equal("Delete Permanently",request.Title); Assert.Equal("Delete Permanently",request.ConfirmText);
        Assert.Contains(@"C:\two\same",request.Message); // the full path of the target's own pair, not of the open one
        // Set to Always ignore in the meantime, the same version is refused as well.
        host.Items("b")[0] = refused;
        await vm.Mute.ExecuteAsync(target); Assert.Null(vm.ErrorMessage);
        await vm.Delete.ExecuteAsync(target);
        Assert.NotNull(vm.ErrorMessage); Assert.Equal(refused,Assert.Single(host.Items("b")));
        Assert.True((await host.Call(HostMethods.ItemSetIgnored,new SetIgnored("b","same",false,Mute:false,Notice:"MutedItem"))).IsOk());
        await vm.Delete.ExecuteAsync(target);
        Assert.Null(vm.ErrorMessage); Assert.Empty(host.Items("b"));
        Assert.Single(host.Items("a"));
    }
}
