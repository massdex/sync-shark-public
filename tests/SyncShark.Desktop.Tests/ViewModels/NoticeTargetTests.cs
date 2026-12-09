using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeTargetTests
{
    [Fact]
    public async Task By_default_every_notice_is_its_own_row_with_its_actions_and_nothing_is_grouped()
    {
        var (vm,host) = await Open();
        host.Sent.Clear(); vm.GroupBy = null; await vm.Load;
        // One page is read and held, as for an expanded group, not the whole list.
        Assert.Null(Assert.Single(host.Sent.OfType<ItemList>()).GroupBy);
        Assert.Empty(vm.ActivityRows.OfType<NoticeGroup>());
        Assert.Equal(["a/1","a/2"],Paths(vm,_ => true)); Assert.True(vm.MorePages);
        var inUse = vm.ActivityRows.OfType<NoticeRow>().First().Target;
        Assert.True(vm.Retry.CanExecute(inUse)); Assert.True(vm.Exclude.CanExecute(inUse));
        vm.Search = "2"; Assert.Equal(["a/2"],Paths(vm,_ => true)); vm.Search = "";
        await vm.NextPage.ExecuteAsync(null); await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm,_ => true));
        await vm.NextPage.ExecuteAsync(null); await vm.Load;
        Assert.Equal(["n","d"],Paths(vm,_ => true)); Assert.False(vm.MorePages); Assert.False(vm.NextPage.CanExecute(null));
        // A new page starts ungrouped on its first page.
        var fresh = new NoticesViewModel(host,new RecordingDialogService());
        Assert.Null(fresh.GroupBy); fresh.Refresh(); await fresh.Load;
        Assert.Equal(["a/1","a/2"],Paths(fresh,_ => true));
    }

    [Fact]
    public async Task Groups_hold_one_page_and_group_actions_page_through_the_host()
    {
        var (vm,host) = await Open();
        NoticeGroup Group(string reason) => vm.ActivityRows.OfType<NoticeGroup>().Single(g => g.Target.Item.Code == reason);
        string[] Shown() => Paths(vm,_ => true);
        Assert.Equal(3,vm.ActivityRows.Count); Assert.Empty(Shown());
        Assert.Equal("4 items: In use.",Group("FailLocalInUse").Title);

        vm.ToggleGroup.Execute(Group("FailLocalInUse")); await vm.Load;
        Assert.Equal(["a/1","a/2"],Shown());
        await vm.NextPage.ExecuteAsync(Group("FailLocalInUse")); await vm.Load;
        Assert.Equal(["b/3","b/4"],Shown()); Assert.False(vm.NextPage.CanExecute(Group("FailLocalInUse")));
        vm.ToggleGroup.Execute(Group("FailNameForbidden")); await vm.Load;
        Assert.False(Group("FailLocalInUse").Expanded); Assert.Equal(["n"],Shown());
        vm.ToggleGroup.Execute(Group("FailLocalInUse")); await vm.Load;
        Assert.Equal(["a/1","a/2"],Shown());

        // Retry all: one call per row of the group across both pages, sent with the group's reason, while one page is shown.
        host.Sent.Clear();
        Assert.Equal("Retry all 4",Group("FailLocalInUse").RetryLabel);
        var held = new List<int>(); host.OnGroupRead = _ => held.Add(vm.ActivityRows.OfType<NoticeRow>().Count());
        await vm.Retry.ExecuteAsync(Group("FailLocalInUse")); await vm.Load;
        host.OnGroupRead = null;
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Sent.OfType<ItemPath>().Select(p => p.Path));
        // The walk's two page reads and the closing refresh's read all happen with no other page shown.
        Assert.Equal([0,0,0],held);
        Assert.All(host.Sent.OfType<ItemPath>(),p => Assert.Equal("FailLocalInUse",p.Notice));
        Assert.Equal(["a/1","a/2"],Shown());

        // Ticked rows only.
        foreach (var row in vm.ActivityRows.OfType<NoticeRow>()) row.Ticked = true;
        Assert.Equal("Retry 2 ticked items",Group("FailLocalInUse").RetryLabel);
        host.Sent.Clear();
        await vm.Retry.ExecuteAsync(Group("FailLocalInUse")); await vm.Load;
        Assert.Equal(["a/1","a/2"],host.Sent.OfType<ItemPath>().Select(p => p.Path));
        await vm.NextPage.ExecuteAsync(Group("FailLocalInUse")); await vm.Load;
        Assert.Equal("Retry all 4",Group("FailLocalInUse").RetryLabel);

        // The row Exclude, Sync again and Keep not synced commands are offered as before.
        var file = vm.ActivityRows.OfType<NoticeRow>().First().Target;
        Assert.True(vm.Exclude.CanExecute(file));
        vm.ToggleGroup.Execute(Group("InfoAppearedOnPc")); await vm.Load;
        var appeared = vm.ActivityRows.OfType<NoticeRow>().Single().Target;
        Assert.True(vm.SyncAgain.CanExecute(appeared)); Assert.True(vm.KeepNotSynced.CanExecute(appeared)); Assert.False(vm.Retry.CanExecute(appeared));
    }

    [Fact]
    public async Task Ticks_stay_only_on_rows_of_the_shown_page()
    {
        var (vm,host) = await Open();
        vm.ToggleGroup.Execute(vm.ActivityRows.OfType<NoticeGroup>().First()); await vm.Load;
        foreach (var row in vm.ActivityRows.OfType<NoticeRow>()) row.Ticked = true;
        var a1 = host.Inner.Items("p").Single(n => n.Item.Path == "a/1");
        host.Inner.Items("p").Remove(a1);
        vm.Refresh(); await vm.Load;
        Assert.Equal(["a/2","b/3"],Paths(vm,_ => true)); Assert.Equal(["a/2"],Paths(vm,r => r.Ticked));
        // The row comes back on the same page: the user never ticked this notice, so it is not ticked.
        host.Inner.Items("p").Insert(0,a1);
        vm.Refresh(); await vm.Load;
        Assert.Equal(["a/1","a/2"],Paths(vm,_ => true)); Assert.Equal(["a/2"],Paths(vm,r => r.Ticked));
    }

    [Fact]
    public async Task A_group_action_on_a_collapsed_group_releases_the_open_page_and_its_pending_read()
    {
        var (vm,host) = await Open();
        NoticeGroup Group(string reason) => vm.ActivityRows.OfType<NoticeGroup>().Single(g => g.Target.Item.Code == reason);
        vm.ToggleGroup.Execute(Group("FailLocalInUse")); await vm.Load;
        host.Reads.Clear(); host.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = vm.NextPage.ExecuteAsync(Group("FailLocalInUse"));
        var held = new List<int>(); host.OnGroupRead = q => { if (q.Group == "FailNameForbidden") held.Add(vm.ActivityRows.OfType<NoticeRow>().Count()); };
        var bulk = vm.Ignore.ExecuteAsync(Group("FailNameForbidden"));
        host.Hold.SetResult(); await Task.WhenAll(next,bulk); await vm.Load;
        host.OnGroupRead = null;
        // The walk read B's page with no other page shown; A's pending Next page was cancelled, and the refresh shows A's page again.
        Assert.Equal([0],held);
        Assert.Contains(host.Reads,t => t.IsCancellationRequested);
        Assert.Equal(["a/1","a/2"],Paths(vm,_ => true));
    }

    [Fact]
    public async Task A_newer_search_cancels_the_read_it_replaces()
    {
        var (vm,host) = await Open();
        vm.ToggleGroup.Execute(vm.ActivityRows.OfType<NoticeGroup>().First()); await vm.Load;
        host.Reads.Clear(); host.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Search = "a"; var first = vm.Load;
        vm.Search = "b"; var second = vm.Load;
        host.Hold.SetResult(); await Task.WhenAll(first,second);
        Assert.Equal(2,host.Reads.Count); Assert.Single(host.Reads,t => t.IsCancellationRequested);
        Assert.Equal(["b/3","b/4"],Paths(vm,_ => true)); Assert.Null(vm.ReadError);
    }

    [Fact]
    public async Task A_page_read_after_a_failed_one_clears_the_failure()
    {
        var (vm,host) = await Open();
        var group = vm.ActivityRows.OfType<NoticeGroup>().First();
        vm.ToggleGroup.Execute(group); await vm.Load;
        host.Fail = true; await vm.NextPage.ExecuteAsync(group); await vm.Load;
        Assert.NotNull(vm.ReadError); Assert.Equal(["a/1","a/2"],Paths(vm,_ => true));
        host.Fail = false; await vm.NextPage.ExecuteAsync(group); await vm.Load;
        Assert.Equal(["b/3","b/4"],Paths(vm,_ => true)); Assert.Null(vm.ReadError);
    }

    // Four rows of one reason (two pages), one ignore-only row and one appeared row; the summary is read.
    [Fact]
    public async Task A_grouping_change_during_a_whole_group_action_does_not_change_the_group_it_walks()
    {
        var (vm,host) = await Open();
        var group = vm.ActivityRows.OfType<NoticeGroup>().Single(g => g.Target.Item.Code == "FailLocalInUse");
        var walked = new List<string?>(); host.OnGroupRead = q => { walked.Add(q.GroupBy); vm.GroupBy = null; };
        await vm.Retry.ExecuteAsync(group); host.OnGroupRead = null;
        Assert.Equal([ItemList.ByReason,ItemList.ByReason],walked);
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Sent.OfType<ItemPath>().Select(p => p.Path));
    }

    private static async Task<(NoticesViewModel Vm,PagedHost Host)> Open()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a/1", "a/2", "b/3", "b/4" })
            inner.Items("p").Add((new(name,"FailLocalInUse","In use.",Actions:["retry","exclude","ignore"]),false));
        inner.Items("p").Add((new("n","FailNameForbidden","Name.",Actions:["ignore"]),false));
        inner.Items("p").Add((new("d","InfoAppearedOnPc","Appeared.",Actions:["syncAgain","keepNotSynced"]),false));
        var host = new PagedHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService());
        vm.GroupBy = ItemList.ByReason; await vm.Load;
        return (vm,host);
    }
    private static string[] Paths(NoticesViewModel vm,Func<NoticeRow,bool> which) => [.. vm.ActivityRows.OfType<NoticeRow>().Where(which).Select(r => r.Target.Item.Path!)];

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
        Assert.Contains("Pair B",Assert.Single(dialogs.Confirmations).Message);
        host.Items("b")[0] = refused;
        await vm.Delete.ExecuteAsync(target);
        Assert.Empty(host.Items("b"));
        Assert.Single(host.Items("a"));
    }
}
