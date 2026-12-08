using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeTargetTests
{
    [Fact]
    public async Task Groups_hold_one_page_and_group_actions_page_through_the_host()
    {
        var inner = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "a/1", "a/2", "b/3", "b/4" })
            inner.Items("p").Add((new(name,"FailLocalInUse","In use.",Actions:["retry","ignore"]),false));
        inner.Items("p").Add((new("n","FailNameForbidden","Name.",Actions:["ignore"]),false));
        inner.Items("p").Add((new("d","InfoAppearedOnPc","Appeared.",Actions:[]),false));
        var host = new PagedHost(inner);
        var vm = new NoticesViewModel(host,new RecordingDialogService());
        vm.Refresh(); await vm.Load;
        NoticeGroup Group(string reason) => vm.ActivityRows.OfType<NoticeGroup>().Single(g => g.Target.Item.Code == reason);
        string[] Shown() => [.. vm.ActivityRows.OfType<NoticeRow>().Select(r => r.Target.Item.Path!)];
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
        await vm.Retry.ExecuteAsync(Group("FailLocalInUse")); await vm.Load;
        Assert.Equal(["a/1","a/2","b/3","b/4"],host.Sent.OfType<ItemPath>().Select(p => p.Path));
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

    // Two rows per group page, so one group spans pages; records every request.
    private sealed class PagedHost(ReleasedCommandHost inner) : IStructuredHost
    {
        public List<object> Sent { get; } = [];
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default)
        {
            lock (Sent) Sent.Add(input!);
            var reply = await inner.Call(method,input,ct);
            if (input is not ItemList { Group: not null } q || reply.Value is not Page<ItemInfo> page) return reply;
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
