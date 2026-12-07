using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class NoticeTargetTests
{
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
