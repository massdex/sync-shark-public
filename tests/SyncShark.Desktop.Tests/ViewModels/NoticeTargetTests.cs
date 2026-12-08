using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeTargetTests
{
    [Fact]
    public async Task Bulk_actions_only_send_for_the_group_and_refresh_once()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        foreach (var name in new[] { "Parent/Nested/A/one", "Parent/Nested/B/two", "Other/three" })
            host.Items("p").Add(TestHost.Notice("Rename the file.",name,null));
        var vm = new NoticesViewModel(host,new RecordingDialogService());
        vm.Refresh(); await vm.Load;
        var group = Assert.Single(vm.ActivityRows.OfType<NoticeGroup>());
        Assert.Equal("Parent/Nested",group.Subtitle);
        Assert.Equal(2,vm.ActivityRows.Count);
        int before=host.Sends;
        await vm.Retry.ExecuteAsync(group); await vm.Load;
        Assert.Equal(before+group.Members.Length+1,host.Sends);
        group=Assert.Single(vm.ActivityRows.OfType<NoticeGroup>());
        await vm.Ignore.ExecuteAsync(group); await vm.Load;
        Assert.Equal("Other/three",Assert.IsType<NoticeRow>(Assert.Single(vm.ActivityRows)).Target.Item.Path);
        vm.Ignored=true; await vm.Load;
        group=Assert.IsType<NoticeGroup>(Assert.Single(vm.ActivityRows));
        Assert.False(vm.Ignore.CanExecute(group)); Assert.False(vm.Retry.CanExecute(group));
        Assert.All(group.Members,row=>Assert.True(vm.Restore.CanExecute(row.Target)));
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
