using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.ViewModels.SyncAll;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class ReleasedWorkspaceTests
{
    private readonly ReleasedPair pair = new("p", "Documents", @"C:\sample", "/sample", "account", "pc");
    private readonly RecordingDialogService dialogs = new();
    private PairsViewModel Editor(ReleasedCommandHost host) => new(host, dialogs, new RecordingExternalActions(), new ConnectionsViewModel(host));

    [Fact]
    public void Pair_heading_and_status_follow_the_actual_target()
    {
        var host = new ReleasedCommandHost(new[] { pair });
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => {}, _ => {}, _ => {});
        Assert.Equal("Ready", home.PairState);
        home.Pause.Execute(null);
        Assert.Equal("Paused", home.PairState);
        home.Resume.Execute(null);
        Assert.Equal("Ready", home.PairState);
        pair.Notices.Add(new("A notice", "file.txt", null));
        home.Refresh();
        Assert.Equal("Needs Attention", home.PairState);
        var editor = Editor(host);
        Assert.Equal("Edit Documents", editor.EditorTitle);
        editor.Selected = null;
        Assert.Null(editor.Selected);
    }

    [Fact]
    public void Dirty_cancel_discard_and_save_have_distinct_effects()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var vm = Editor(host); vm.Draft = "FileExtension:*.TMP";
        var sends = host.Sends; Assert.False(vm.ResolveDraft()); Assert.Equal(sends,host.Sends);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; Assert.True(vm.ResolveDraft()); Assert.Empty(vm.Draft); Assert.Equal(sends,host.Sends);
        vm.Draft = "FileExtension:*.TMP"; dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save; Assert.True(vm.ResolveDraft()); Assert.Equal("FileExtension:.tmp",vm.Draft); Assert.Equal(vm.Draft,pair.Rules);
    }

    [Fact]
    public void Home_refresh_counts_visible_notices_and_notifies_without_changing_selection()
    {
        pair.Notices.Add(new("visible", "a", null)); pair.Notices.Add(new("hidden", "b", null, true));
        var host = new ReleasedCommandHost(new[] { pair });
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => {}, _ => {}, _ => {});
        Assert.Equal(1, home.NoticeCount);
        var changes = new List<string?>(); home.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        host.Execute("ignore", ("--pair",pair.Id), ("--rel","a")); home.Refresh();
        Assert.Equal(0, home.NoticeCount); Assert.Contains(nameof(home.NoticeCount),changes); Assert.Contains(nameof(home.LastFinish),changes);
    }

    [Fact]
    public void Tray_quit_respects_dirty_editor_cancellation()
    {
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), new ReleasedCommandHost(new[] {pair}));
        var quits = 0; shell.QuitRequested += () => quits++; shell.PairsPage!.Draft = "FileName:pending";
        shell.Tray.QuitCommand.Execute(null); Assert.Equal(0,quits); Assert.Equal("FileName:pending",shell.PairsPage.Draft);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; shell.Tray.QuitCommand.Execute(null); Assert.Equal(1,quits);
    }

    [Fact]
    public void Cancelling_notice_side_picker_sends_no_command()
    {
        pair.Notices.Add(new("visible","doc/a",null)); var host = new ReleasedCommandHost(new[] {pair});
        var vm = new NoticesViewModel(host,dialogs) {Row=pair.Notices[0]}; var before=host.Sends; vm.Exclude.Execute(null);
        Assert.Equal((pair.Id,"doc/a"),Assert.Single(dialogs.SidePrompts)); Assert.Equal(before,host.Sends); Assert.Empty(pair.Exclusions);
    }

    [Theory]
    [InlineData("dropbox")]
    [InlineData("local")]
    public void Notice_and_editor_share_exclusions_without_touching_other_rules(string side)
    {
        pair.Notices.Add(new("unchanged notice", "doc/a", null)); pair.Exclusions.Add(("local","keep"));
        var host = new ReleasedCommandHost(new[] { pair }); var editor = Editor(host);
        var notices = new NoticesViewModel(host, dialogs) { Row = pair.Notices[0] };
        dialogs.ExclusionSideAnswer = side; notices.Exclude.Execute(null); Assert.Equal((pair.Id,"doc/a"), Assert.Single(dialogs.SidePrompts)); Assert.Contains((side,"doc/a"), pair.Exclusions); Assert.Contains(editor.ExcludedPaths, path => path.Contains("doc/a"));
        editor.Side = side; editor.PathText = "doc/a"; editor.Include.Execute(null); Assert.Equal(("local","keep"),Assert.Single(pair.Exclusions));
        Assert.Single(pair.Notices);
    }
    [Fact]
    public void Pathless_or_hidden_rows_cannot_delete_and_cancel_sends_nothing()
    {
        var host = new ReleasedCommandHost(new[] { pair }); var notices = new NoticesViewModel(host, dialogs);
        pair.Notices.Add(new("pair problem",null,null)); notices.Row = pair.Notices[0]; Assert.False(notices.Retry.CanExecute(null));
        pair.Notices.Add(new("versioned","file","opaque")); notices.Row = pair.Notices[1]; dialogs.ConfirmResult = false;
        var before = host.Sends; notices.Delete.Execute(null); Assert.Equal(before,host.Sends); Assert.Equal(2,pair.Notices.Count);
        notices.Ignore.Execute(null); notices.Ignored = true; notices.Row = Assert.Single(notices.Rows); Assert.False(notices.Delete.CanExecute(null));
        notices.Restore.Execute(null); notices.Ignored=false; Assert.Equal(2,notices.Rows.Count());
    }
    [Fact]
    public void Lost_delete_is_sent_once_and_not_replayed_on_refresh()
    {
        pair.Notices.Add(new("refusal","file","v1")); var host = new ReleasedCommandHost(new[] {pair}); var n = new NoticesViewModel(host,dialogs) { Row=pair.Notices[0] };
        host.LoseNextReply=true; var before=host.Sends; n.Delete.Execute(null); Assert.Equal(before+1,host.Sends); Assert.Empty(pair.Notices); Assert.NotEmpty(n.Output);
    }
    [Fact]
    public void Search_does_not_change_config_and_remove_cancel_does_not_dispatch()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var vm = Editor(host); vm.Search = "missing"; Assert.Empty(vm.Pairs); vm.Clear.Execute(null); Assert.Single(vm.Pairs);
        dialogs.ConfirmResult=false; var before=host.Sends; vm.Remove.Execute(null); vm.ResetRoots.Execute(null); Assert.Equal(before,host.Sends); Assert.Single(host.Pairs); Assert.Contains(pair.Local,dialogs.Confirmations.Last().Message);
        dialogs.ConfirmResult=true; vm.Remove.Execute(null); Assert.Empty(host.Pairs);
    }
    [Fact]
    public void Connect_returns_an_ID_for_Add_but_never_creates_a_pair()
    {
        var host = new ReleasedCommandHost(Array.Empty<ReleasedPair>()); var connections = new ConnectionsViewModel(host); connections.Connect.Execute(null);
        var id = Assert.Single(connections.Ids); Assert.Empty(host.Pairs);
        var vm = new AddPairViewModel(host, dialogs, connections); vm.Load(); Assert.Equal(id,vm.SelectedAccount);
        vm.NameText="Sample"; vm.LocalRoot=AppContext.BaseDirectory; vm.DropboxPath="/sample"; dialogs.ConfirmResult=false;
        var before=host.Sends; vm.CreateCommand.Execute(null); Assert.Equal(before,host.Sends);
        dialogs.ConfirmResult=true; vm.CreateCommand.Execute(null); Assert.True(vm.Created); Assert.Equal(vm.CreatedPairId,Assert.Single(host.Pairs).Id);
    }
    [Fact]
    public async Task A_dirty_editor_keeps_its_target_and_guards_both_tray_repairs()
    {
        var host = TestHost.CreateHost();
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        var editor = shell.PairsPage;
        var a = editor.Selected!;
        var b = shell.Tray.Pairs.First(row => row.PairId != a.Id && row.IsOn);
        editor.Draft = "FileName:pending.txt";
        var sends = host.Commands.Sends;
        editor.Selected = host.Commands.Pairs.Single(row => row.Id == b.PairId);
        editor.Search = b.Name;
        shell.Tray.SyncNowPair.Execute(b); shell.Tray.SyncAllCommand.Execute(null);
        Assert.Equal(sends, host.Commands.Sends); Assert.Same(a, editor.Selected); Assert.Empty(editor.Search);
        Assert.Equal("FileName:pending.txt", editor.Draft);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save;
        shell.Tray.SyncNowPair.Execute(b); Assert.Equal(editor.Draft, a.Rules); Assert.NotNull(shell.Tray.LastOutcome);
        editor.Draft = "FileName:discard.txt"; dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard;
        shell.Tray.SyncAllCommand.Execute(null); Assert.Equal("FileName:pending.txt", a.Rules);
    }

    [Fact]
    public void Add_retains_its_exact_connection_across_cancel_and_disconnect()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var owner = new ConnectionsViewModel(host);
        var add = new AddPairViewModel(host, dialogs, owner); add.Load(); add.ConnectAccount.Execute(null);
        var id = add.SelectedAccount!; Assert.NotEqual(pair.Account, id); Assert.Single(host.Pairs);
        var reopened = new AddPairViewModel(host, dialogs, owner); reopened.Load(); Assert.Contains(id, reopened.Accounts);
        owner.Selected = id; owner.Disconnect.Execute(null); Assert.Contains(id, owner.Output); Assert.Null(owner.Selected);
        reopened.Load(); Assert.DoesNotContain(id, reopened.Accounts); Assert.Contains(pair.Account, reopened.Accounts);
    }

    [Fact]
    public void Repair_traversal_continues_after_refusal_and_skips_disabled_pair()
    {
        var second = new ReleasedPair("p2","Two","C:/sample2","/two","account","pc"); var off = new ReleasedPair("p3","Three","C:/sample3","/three","account","pc");
        var host = new ReleasedCommandHost(new[]{pair,second,off}); host.Execute("pause",("--pair",pair.Id)); host.Execute("pairs disable",("--pair",off.Id));
        var before=host.Sends; var result=SyncAllCoordinator.RepairEnabledPairs(host); Assert.Equal(before+3,host.Sends); Assert.Contains(pair.Name,result); Assert.Contains(second.Name,result); Assert.DoesNotContain(off.Name,result);
    }
}
