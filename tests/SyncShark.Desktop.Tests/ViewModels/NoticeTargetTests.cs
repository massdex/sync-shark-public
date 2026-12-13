using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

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
        Assert.Equal(["n:","d"],Paths(vm)); Assert.False(vm.MorePages); Assert.False(vm.NextPage.CanExecute(null));
        // A new page starts unfiltered on its first page.
        var fresh = new NoticesViewModel(host,new RecordingDialogService());
        fresh.Refresh(); await fresh.Load;
        Assert.False(fresh.FilterActive); Assert.Equal(["a/1","a/2"],Paths(fresh));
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

        // Retry all: one call per row of the set across both pages, sent with the reason.
        host.Sent.Clear();
        Assert.Equal("Retry all 4",vm.RetryLabel); Assert.True(vm.Retry.CanExecute(vm.Choices));
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Sent.OfType<ItemPath>().Select(p => p.Path));
        Assert.All(host.Sent.OfType<ItemPath>(),p => Assert.Equal("FailLocalInUse",p.Notice));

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
        var walked = new List<string?>(); host.OnGroupRead = q => { walked.Add(q.Group); vm.Choices.Clear(); };
        await vm.Retry.ExecuteAsync(vm.Choices); host.OnGroupRead = null;
        // The walk ends with a refresh whose reads still add to Sent; wait for it before reading Sent.
        await vm.Load;
        Assert.Equal(["FailLocalInUse","FailLocalInUse"],walked.Take(2));
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Sent.OfType<ItemPath>().Select(p => p.Path));
    }

    [Fact]
    public async Task Search_narrows_the_counts_and_every_set_action_like_the_list()
    {
        var (vm,host) = await Open();
        // A reason and a search: the list, the count and Retry all keep to the matching rows of the reason.
        await Choose(vm,"Open in another app");
        vm.Search = "b"; await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm)); Assert.Equal("Retry all 2",vm.RetryLabel);
        host.Sent.Clear();
        await vm.Retry.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["b/3","b/4"],host.Sent.OfType<ItemPath>().Select(p => p.Path));
        Assert.All(host.Sent.OfType<ItemList>(),q => Assert.Equal("b",q.Search));

        // No reason: a search that leaves out the rows without Retry offers it; Ignore all walks both pages of matching rows while it hides them.
        vm.Choices.Reasons.Single(c => c.Selected).Selected = false; await vm.Load;
        vm.Search = "/"; await vm.Load;
        Assert.Equal(["a/1","a/2"],Paths(vm)); Assert.True(vm.MorePages);
        Assert.Equal(["Open in another app (4)"],vm.Choices.Reasons.Select(c => c.Label));
        Assert.True(vm.Retry.CanExecute(vm.Choices)); Assert.Equal("Ignore all 4",vm.IgnoreLabel);
        host.Sent.Clear();
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Sent.OfType<SetIgnored>().Select(p => p.Path));
        Assert.All(host.Sent.OfType<ItemList>(),q => Assert.Equal("/",q.Search));
        Assert.All(host.Inner.Items("p").Where(n => n.Item.Path is "n:" or "d"),n => Assert.False(n.Hidden));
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
        Assert.Equal(["b/3","b/4"],Paths(vm)); Assert.Equal("Retry all 2",vm.RetryLabel); Assert.True(vm.Retry.CanExecute(vm.Choices));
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
        Assert.DoesNotContain(vm.Choices.Reasons,c => c.Label.StartsWith("Paused",StringComparison.Ordinal));
        vm.Search = "a"; await vm.Load;
        Assert.DoesNotContain(vm.ActivityRows,r => r.Target.Item.Path == null);
    }

    private static async Task<(NoticesViewModel Vm,PagedHost Host)> Open()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a/1", "a/2", "b/3", "b/4" })
            inner.Items("p").Add((new(name,"FailLocalInUse","In use.",Actions:["retry","exclude","ignore"]),false));
        inner.Items("p").Add((new("n:","FailNameForbidden","Name.",Actions:["ignore"]),false));
        inner.Items("p").Add((new("d","InfoAppearedOnPc","Appeared.",Actions:["syncAgain","keepNotSynced"]),false));
        var host = new PagedHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService());
        vm.Refresh(); await vm.Load;
        return (vm,host);
    }
    private static string[] Paths(NoticesViewModel vm) => [.. vm.ActivityRows.Select(r => r.Target.Item.Path!)];
    private static async Task Choose(NoticesViewModel vm,string label) { vm.Choices.Reasons.Single(c => c.Label.StartsWith(label,StringComparison.Ordinal)).Selected = true; await vm.Load; }

    // Two rows per group page and per ungrouped page, so one group or the list spans pages; records every request and can hold, fail or watch group page reads.
    private sealed class PagedHost(ReleasedCommandHost inner) : IStructuredHost
    {
        public ReleasedCommandHost Inner => inner;
        public List<object> Sent { get; } = [];
        public List<CancellationToken> Reads { get; } = [];
        public bool Fail { get; set; }
        public TaskCompletionSource? Hold { get; set; }
        public Action<ItemList>? OnGroupRead { get; set; }
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            lock (Sent) Sent.Add(input!);
            if (input is ItemList { Group: not null } read) {
                lock (Sent) Reads.Add(ct);
                OnGroupRead?.Invoke(read);
                if (Hold is {} hold) await hold.Task.WaitAsync(ct);
                if (Fail) return new(ApiResult.Unavailable);
            }
            var reply = await inner.Call(method,input,ct);
            if (input is not ItemList q || q is { GroupBy: not null, Group: null } || reply.Value is not Page<ItemInfo> page) return reply;
            var rest = page.Items.Where(i => q.After == null || string.CompareOrdinal(i.Path,q.After) > 0).ToArray();
            return reply with { Value = new Page<ItemInfo>(rest.Take(2).ToArray(),rest.Length > 2 ? rest[1].Path : null) };
        }
    }

    [Fact]
    public async Task Delete_uses_the_explicit_pair_and_refused_version_not_the_selection()
    {
        var a = TestHost.Pair("a","Pair A",@"C:\one","/one","account");
        var b = TestHost.Pair("b","Pair B",@"C:\two","/two","account");
        var host = new ReleasedCommandHost([a,b]);
        var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host,dialogs);
        var refused = TestHost.Notice("refused","same","old");
        host.Items("a").Add(refused);
        host.Items("b").Add(TestHost.Notice("replacement","same","new"));
        vm.Row = refused.Item1;
        var target = new NoticeTarget("b","Pair B",refused.Item1,false);
        await vm.Delete.ExecuteAsync(target);
        Assert.Equal("old",Assert.Single(host.Items("a")).Item.Version);
        Assert.Equal("new",Assert.Single(host.Items("b")).Item.Version);
        var request=Assert.Single(dialogs.Confirmations); Assert.Contains("Pair B",request.Message);
        Assert.Equal("Delete Permanently",request.Title); Assert.Equal("Delete permanently",request.ConfirmText);
        host.Items("b")[0] = refused;
        await vm.Delete.ExecuteAsync(target);
        Assert.Empty(host.Items("b"));
        Assert.Single(host.Items("a"));
    }
}
