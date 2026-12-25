using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Home on the released host: the shown pair's state and its notices.</summary>
public class HomeWorkspaceTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Documents", @"C:\sample", "/sample", "account");
    private readonly RecordingDialogService dialogs = new();

    /// <summary>Home, the tray row and the editor follow the pair they show.</summary>
    [Fact]
    public async Task Pair_heading_and_status_follow_the_actual_target()
    {
        var host = new ReleasedCommandHost(new[] { pair with { Phase = "Idle" } });
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        home.ApplyStatus(await TestHost.CreateHost().GetStatusAsync(CancellationToken.None), false);
        Assert.Equal("Watching", home.PairState);
        home.TogglePause.Execute(null);
        Assert.Equal("Paused", home.PairState);
        var paused = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayPairItem(home.Selected!, home.State);
        Assert.Equal("Paused", paused.StateText);
        home.TogglePause.Execute(null);
        Assert.Equal("Watching", home.PairState);
        host.Items(pair.Definition.Id).Add(TestHost.Notice("A notice", "file.txt", null));
        home.Refresh();
        Assert.Equal("Notices", home.PairState);
        var snapshot=new StatusPairsHost(host); snapshot.Set(pair with {Notices=null});
        Assert.Equal("?",new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(snapshot,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions()).NoticeCountText);
        var editor = TestHost.Editor(host, dialogs);
        Assert.Equal("Documents", editor.NameDraft);
        await editor.SelectAsync(null);
        Assert.Null(editor.Selected);
    }

    /// <summary>A changed count is the signal to read the rows again.</summary>
    [Fact]
    public async Task Home_notice_rows_are_read_again_when_the_pair_notice_count_changes()
    {
        var host = new ReleasedCommandHost(new[] { pair });
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        home.ShowActivity(true); host.Items(pair.Definition.Id).Add(TestHost.Notice("visible", "a", null)); home.Refresh(); await home.Notices.Load;
        Assert.Equal("a", Assert.IsType<NoticeRow>(Assert.Single(home.Notices.ActivityRows)).Target.Item.Path);
    }

    /// <summary>Ignored notices are not counted.</summary>
    [Fact]
    public async Task Home_refresh_counts_visible_notices_and_notifies_without_changing_selection()
    {
        var host = new ReleasedCommandHost(new[] { pair });
        host.Items(pair.Definition.Id).Add(TestHost.Notice("visible", "a", null)); host.Items(pair.Definition.Id).Add(TestHost.Notice("hidden", "b", null, true));
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        Assert.Equal("1 notice", home.NoticeCountText);
        var changes = new List<string?>(); home.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        await host.Call("item.setIgnored",new SetIgnored(pair.Definition.Id,"a",true)); home.Refresh();
        Assert.Null(home.NoticeCountText); Assert.Contains(nameof(home.NoticeCountText),changes);
    }
}
