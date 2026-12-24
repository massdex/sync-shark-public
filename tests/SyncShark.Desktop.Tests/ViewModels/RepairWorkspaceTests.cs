using Massdex.SyncShark.Desktop.ViewModels.SyncAll;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Repair of all pairs on the released host.</summary>
public class RepairWorkspaceTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Documents", @"C:\sample", "/sample", "account");
    private readonly RecordingDialogService dialogs = new();

    /// <summary>Nothing to repair is said, not hidden.</summary>
    [Fact]
    public async Task Sync_all_with_every_pair_paused_explains_why_nothing_ran()
    {
        var host = new ReleasedCommandHost([pair with { Definition = pair.Definition with { Rules = pair.Definition.Rules with { Paused = true } } }]);
        Assert.Equal("No pairs are syncing",await SyncAllCoordinator.RepairSyncingPairs(host,host.Pairs)); Assert.Equal(0,host.Sends);
    }

    /// <summary>One refusal does not stop the other pairs.</summary>
    [Fact]
    public async Task Repair_traversal_continues_after_refusal_and_skips_paused_pair()
    {
        var second = TestHost.Pair("p2","Two","C:/sample2","/two","account"); var off = TestHost.Pair("p3","Three","C:/sample3","/three","account");
        var refusing = pair with { Definition = pair.Definition with { LastError = "Refused" } };
        var host = new ReleasedCommandHost(new[]{refusing,second,off}); await host.Call("pair.setPaused",new SetPaused(true,off.Definition.Id));
        var before=host.Sends; var result=await SyncAllCoordinator.RepairSyncingPairs(host,host.Pairs); Assert.Equal(before+2,host.Sends); Assert.Contains(pair.Definition.Name,result); Assert.Contains(second.Definition.Name,result); Assert.DoesNotContain(off.Definition.Name,result);
        var page=TestHost.Editor(host, dialogs); await page.SyncAll.ExecuteAsync(); Assert.Equal(pair.Definition.Name + ": Refused",page.ErrorMessage);
    }
}
