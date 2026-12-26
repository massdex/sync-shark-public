using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.SyncAll;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Repair of one pair and of all pairs on the released host.</summary>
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

    /// <summary>On Pairs, on Activity and in the tray, Repair waits while its pair is paused and follows a pause and a resume with the host's signal
    /// alone, also in a menu that was opened before. A Repair that runs can still be cancelled.</summary>
    [Fact]
    public void Repair_waits_while_its_pair_is_paused()
    {
        var paused = pair with { Running = false, Definition = pair.Definition with { Rules = pair.Definition.Rules with { Paused = true } } };
        var host = new StatusPairsHost(new ReleasedCommandHost([pair])); host.Set(pair);
        var pairs = new PairsViewModel(host, dialogs, new RecordingExternalActions(), new ConnectionsViewModel(host, new RecordingExternalActions()));
        using var runs = new RunsViewModel(new SynchronousDispatcher(), host, new RecordingExternalActions());
        using var tray = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null, new SynchronousDispatcher(), host, () => {}, _ => Task.CompletedTask, () => {}, dialogs, new RecordingExternalActions());
        void Show(PairInfo now) {
            host.Set(now); pairs.Refresh(); _ = runs.ApplyPairsAsync(host.Pairs, true, requestedPair: "p");
            tray.ApplyStatus(new StatusRead(ApiResult.Success, new("sample", ApiWire.Version, ["pair.get"], HostInfo.Ready, null, 1), [now]), false, true);
        }
        Show(pair);
        (AsyncRelayCommand Command, object Opened)[] places = [(pairs.Sync, pair), (runs.SyncNowCommand, runs.RepairTarget!), (tray.SyncNowPair, tray.Pairs.Single())];
        var asked = new int[places.Length];
        for (var i = 0; i < places.Length; i++) { var at = i; places[i].Command.CanExecuteChanged += (_, _) => asked[at]++; }
        void Expect(PairInfo now, bool can) {
            Array.Clear(asked); Show(now);
            Assert.All(asked, count => Assert.True(count > 0)); Assert.All(places, place => Assert.Equal(can, place.Command.CanExecute(place.Opened)));
        }
        Expect(paused, false); Expect(pair, true);
        host.Set(paused); Assert.True(pairs.Sync.CanExecute(paused with { CanCancelRepair = true }));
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
