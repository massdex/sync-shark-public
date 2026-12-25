using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.ViewModels.SyncAll;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class ReleasedWorkspaceTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Documents", @"C:\sample", "/sample", "account");
    private readonly RecordingDialogService dialogs = new();
    private PairsViewModel Editor(ReleasedCommandHost host) => new(host, dialogs, new RecordingExternalActions(), new ConnectionsViewModel(host, new RecordingExternalActions()));

    [Fact]
    public void Failed_status_keeps_last_known_pairs_but_a_successful_empty_page_clears_them()
    {
        using var host=new Massdex.SyncShark.Desktop.Host.LiveHost(); host.ReadPairs([pair]);
        Assert.Empty(host.ReadPairs(null)); Assert.Equal(pair,Assert.Single(host.Pairs));
        host.ReadPairs([]); Assert.Empty(host.Pairs);
    }
    [Fact]
    public void Equal_snapshots_leave_the_bound_list_and_selection_untouched()
    {
        var editor=Editor(new ReleasedCommandHost([pair])); var rows=editor.Pairs; var selected=editor.Selected;
        var changes=new List<string?>(); editor.PropertyChanged+=(_,e)=>changes.Add(e.PropertyName);
        editor.Refresh(); Assert.Same(rows,editor.Pairs); Assert.Same(selected,editor.Selected);
        Assert.DoesNotContain(nameof(editor.Pairs),changes); Assert.DoesNotContain(nameof(editor.Selected),changes);
    }
    [Fact]
    public async Task Other_pair_status_changes_do_not_replace_rows_or_reopen_a_closed_editor()
    {
        var other=TestHost.Pair("b","Pair B",@"C:\B","/B","account");
        var host=new ReleasedCommandHost([pair,other]);var editor=Editor(host);var first=editor.SelectedRow;var second=editor.Pairs[1];
        host.Items(other.Definition.Id).Add(TestHost.Notice("notice","file",null,false));editor.Refresh();
        Assert.Same(first,editor.SelectedRow);Assert.Same(second,editor.Pairs[1]);Assert.Equal(1,second.Facts.Notices);
        await editor.SelectAsync(null);host.Items(other.Definition.Id).Clear();editor.Refresh();
        Assert.Null(editor.SelectedRow);Assert.Null(editor.Selected);Assert.Equal(0,second.Facts.Notices);
    }
    [Fact]
    public async Task Status_omission_does_not_close_the_editor()
    {
        var host=new ReleasedCommandHost([pair]); var editor=Editor(host); var selected=editor.Selected;
        await host.Call("pair.remove",new RemovePair(pair.Definition.Id,"now")); Assert.Empty(host.Pairs);
        editor.Refresh(); Assert.Same(selected,editor.Selected); Assert.Equal(selected,Assert.Single(editor.Pairs).Facts);
    }
    [Fact]
    public async Task Manage_opens_the_Dropbox_account_page_without_sending_a_host_command()
    {
        var host = new ReleasedCommandHost([pair]); var external = new RecordingExternalActions();
        var accounts = new ConnectionsViewModel(host, external); await accounts.LoadAccounts();
        var sends = host.Sends; await accounts.Manage.ExecuteAsync(pair.Definition.ConnectionId);
        Assert.Equal("https://www.dropbox.com/account", Assert.Single(external.OpenedLinks));
        Assert.Equal(sends, host.Sends);
    }

    [Fact]
    public async Task Common_rules_merge_into_the_draft_without_saving_or_duplicating_entries()
    {
        var host = new ReleasedCommandHost([pair]); var vm = Editor(host);
        vm.Draft = "FileName:keep;FileExtension:.tmp";
        await vm.AddPreset.ExecuteAsync("FileExtension:.tmp;FileExtension:.temp");
        Assert.Equal("FileExtension:.temp;FileExtension:.tmp;FileName:keep", vm.Draft);
        Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
        await vm.Save.ExecuteAsync(); Assert.Equal(3, host.Pairs.Single().Definition.Rules.Ignores.Count);
    }

    [Fact]
    public void Future_files_default_changes_without_applying_pending_ignore_rules()
    {
        var host = new ReleasedCommandHost([pair]); var vm = Editor(host);
        vm.Draft = "FileName:pending"; vm.NewFilesOnlineOnly.Value = true;
        Assert.True(vm.NewFilesOnlineOnly.Value); Assert.True(host.Pairs.Single().Definition.Rules.NewFilesOnlineOnly);
        Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
        vm.NewFilesOnlineOnly.Value = false; Assert.False(host.Pairs.Single().Definition.Rules.NewFilesOnlineOnly);
    }

    [Fact]
    public async Task Availability_targets_the_chosen_pair_and_path_and_rejects_an_outside_file()
    {
        var host = new ReleasedCommandHost([pair]); var vm = Editor(host);
        dialogs.FileToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"file.txt");
        await vm.PickFile.ExecuteAsync(); await vm.KeepOnPc.ExecuteAsync();
        Assert.Equal(new Pin(pair.Definition.Id,"file.txt",true), host.LastPin);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"folder");
        await vm.PickFolder.ExecuteAsync(); await vm.FreeSpace.ExecuteAsync();
        Assert.Equal(new Pin(pair.Definition.Id,"folder",false), host.LastPin);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"other");
        await vm.BrowseLocal.ExecuteAsync();
        Assert.Equal(dialogs.FolderToPick,vm.Chosen!.LocalRoot);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"..reports");
        await vm.BrowseLocal.ExecuteAsync();
        Assert.Equal(dialogs.FolderToPick,vm.Chosen!.LocalRoot); Assert.False(vm.HasError);
        dialogs.FolderToPick = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(pair.Definition.LocalRoot)!,"sibling");
        await vm.BrowseLocal.ExecuteAsync();
        Assert.Equal(dialogs.FolderToPick,vm.Chosen!.LocalRoot); Assert.False(vm.HasError);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"other");
        await vm.BrowseLocal.ExecuteAsync(); Assert.False(vm.HasError);
        vm.ShowRemoteFolder(new(vm,pair.Definition,"dropbox","remote","remote",true));
        Assert.Equal("remote",Assert.Single(vm.RemoteTree).RelativePath); Assert.Equal("folder",vm.PathText);
        dialogs.FileToPick = @"C:\outside.txt"; await vm.PickFile.ExecuteAsync(); await vm.FreeSpace.ExecuteAsync();
        Assert.True(vm.HasError); Assert.Equal(2,host.Sends);
    }

    [Fact]
    public async Task Pair_heading_and_status_follow_the_actual_target()
    {
        var host = new ReleasedCommandHost(new[] { pair with { Phase = "Idle" } });
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {});
        home.ApplyStatus(await TestHost.CreateHost().GetStatusAsync(CancellationToken.None), false);
        Assert.Equal("Watching", home.PairState);
        home.TogglePause.Execute(null);
        Assert.Equal("Paused", home.PairState);
        var paused = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayPairItem(home.Selected!, home.State);
        Assert.Equal("Paused", paused.StateText);
        Assert.Equal("Not available yet", paused.WaitingText);
        home.TogglePause.Execute(null);
        Assert.Equal("Watching", home.PairState);
        host.Items(pair.Definition.Id).Add(TestHost.Notice("A notice", "file.txt", null));
        home.Refresh();
        Assert.Equal("Needs attention", home.PairState);
        var snapshot=new StatusPairsHost(host); snapshot.Set(pair with {Notices=null});
        Assert.Null(new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(snapshot,_=>Task.CompletedTask,_=>{},_=>{}).NoticeCountText);
        var editor = Editor(host);
        Assert.Equal("Documents", editor.NameDraft);
        await editor.SelectAsync(null);
        Assert.Null(editor.Selected);
    }

    [Fact]
    public async Task Rename_changes_the_selected_name_without_saving_pending_rules()
    {
        var host = new ReleasedCommandHost([pair]); var vm = Editor(host);
        vm.Draft = "FileName:pending"; vm.NameDraft = "New name"; vm.Refresh();
        await vm.Rename.ExecuteAsync();
        Assert.Equal("New name", host.Pairs.Single().Definition.Name); Assert.Equal("New name", vm.Selected!.Definition.Name);
        Assert.Equal("FileName:pending", vm.Draft); Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
    }

    [Fact]
    public async Task Rename_uses_the_host_reply_before_the_next_status_snapshot()
    {
        var host = new ReleasedCommandHost([pair]);
        var snapshot = new CachedPairs(host);
        var vm = new PairsViewModel(snapshot, dialogs, new RecordingExternalActions(), new(snapshot, new RecordingExternalActions()));
        vm.NameDraft = "Renamed";
        await vm.Rename.ExecuteAsync();
        Assert.Equal("Renamed", host.Pairs.Single().Definition.Name);
        Assert.Equal("Renamed", vm.Selected!.Definition.Name);
        Assert.Equal("Renamed", vm.Pairs.Single().Facts.Definition.Name);
        Assert.Equal("Renamed", vm.NameDraft);
    }

    private sealed class CachedPairs(ReleasedCommandHost host) : Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        public IReadOnlyCollection<PairInfo> Pairs { get; } = host.Pairs;
        public string? UnavailableReason => host.UnavailableReason;
        public event Action? Changed { add => host.Changed += value; remove => host.Changed -= value; }
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) => host.Call(method,input,ct);
    }

    [Fact]
    public async Task Saving_an_ignore_draft_keeps_a_concurrent_name_change()
    {
        var host = new ReleasedCommandHost([pair]); var editor = Editor(host);
        editor.Draft = "FileName:sample";
        await host.Call("pair.update",new PairUpdate(pair.Definition.Id,Name:"Concurrent"));
        await editor.Save.ExecuteAsync();
        var saved = host.Pairs.Single().Definition;
        Assert.Equal("Concurrent",saved.Name); Assert.Equal("sample",Assert.Single(saved.Rules.Ignores).Value);
    }

    [Fact]
    public async Task Dirty_cancel_discard_and_save_have_distinct_effects()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var vm = Editor(host);
        vm.ExplorerIcon.Value = true;
        Assert.True(host.Pairs.Single().Definition.Rules.DropboxIcon);
        Assert.True(vm.ExplorerIcon.Value); Assert.True(await vm.ResolveDraft());
        vm.Draft = "FileExtension:*.TMP"; vm.ExplorerIcon.Value = false;
        Assert.False(host.Pairs.Single().Definition.Rules.DropboxIcon); Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
        var sends = host.Sends; Assert.False(await vm.ResolveDraft()); Assert.Equal(sends,host.Sends);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; Assert.True(await vm.ResolveDraft()); Assert.Empty(vm.Draft); Assert.Equal(sends,host.Sends);
        vm.Draft = "FileExtension:*.TMP"; dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save; Assert.True(await vm.ResolveDraft()); Assert.Equal("FileExtension:.tmp",vm.Draft); Assert.Equal(".tmp",Assert.Single(host.Pairs.Single().Definition.Rules.Ignores).Value);
    }

    [Fact]
    public async Task Home_notice_rows_are_read_again_when_the_pair_notice_count_changes()
    {
        var host = new ReleasedCommandHost(new[] { pair });
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {});
        home.ShowActivity(true); host.Items(pair.Definition.Id).Add(TestHost.Notice("visible", "a", null)); home.Refresh(); await home.Notices.Load;
        Assert.Equal("a", Assert.IsType<NoticeRow>(Assert.Single(home.Notices.ActivityRows)).Target.Item.Path);
    }

    [Fact]
    public async Task Home_refresh_counts_visible_notices_and_notifies_without_changing_selection()
    {
        var host = new ReleasedCommandHost(new[] { pair });
        host.Items(pair.Definition.Id).Add(TestHost.Notice("visible", "a", null)); host.Items(pair.Definition.Id).Add(TestHost.Notice("hidden", "b", null, true));
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {});
        Assert.Equal("1 notice", home.NoticeCountText);
        var changes = new List<string?>(); home.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        await host.Call("item.setIgnored",new SetIgnored(pair.Definition.Id,"a",true)); home.Refresh();
        Assert.Null(home.NoticeCountText); Assert.Contains(nameof(home.NoticeCountText),changes);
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
    public void Cancelling_notice_confirmation_only_previews_and_never_changes_rules()
    {
        var host = new ReleasedCommandHost(new[] {pair}); host.Items(pair.Definition.Id).Add(TestHost.Notice("visible","doc/a",null));
        var vm = new NoticesViewModel(host,dialogs); vm.ShowVisible(pair); vm.Row=host.Items(pair.Definition.Id)[0].Item; dialogs.ConfirmResult=false; var before=host.Sends; vm.Exclude.Execute(null);
        Assert.Equal(before+1,host.Sends); Assert.Null(vm.ErrorMessage); Assert.Empty(host.Pairs.Single().Definition.Rules.Exclusions);
    }

    [Fact]
    public void Notice_row_shows_leaf_and_keeps_the_path_and_reason()
    {
        const string path="Parent/Child/example.txt";
        var (item,_)=TestHost.Notice("notice",path,null);
        var row=new NoticeRow(new(pair.Definition.Id,pair.Definition.Name,item,false),null);
        Assert.Equal("example.txt",row.Title); Assert.Contains(path,row.Subtitle); Assert.Contains(item.Text!,row.Subtitle);
        Assert.Equal(path,row.Target.Item.Path);
        var root=new NoticeRow(row.Target with { Item=item with { Path="example.txt" } },null);
        Assert.Equal(item.Text,root.Subtitle);
    }

    /// <summary>Local faults use connection text without changing ordinary refusal text.</summary>
    [Theory]
    [InlineData(ApiResult.Unavailable,"Sync Shark is unavailable")]
    [InlineData(ApiResult.NotRunning,"Sync Shark isn't running")]
    [InlineData(ApiResult.NotTrusted,"This Sync Shark copy can't be verified")]
    public void Local_host_errors_do_not_blame_the_named_pair(string status,string expected)
    {
        var reply = new ApiResult(status);
        Assert.Equal(expected,HostOutcomeText.Display(reply)); Assert.Equal(expected,HostOutcomeText.Failure("Dropbox",reply));
        Assert.Equal("Dropbox: provider refused",HostOutcomeText.ForPair("Dropbox",reply with { Reason = "provider refused" }));
        Assert.Equal("Pair A: Sync Shark did not complete the change.",HostOutcomeText.Failure("Pair A",new(ApiResult.NotReady)));
        Assert.Equal("Sync Shark did not complete the change.",HostOutcomeText.Display(new(ApiResult.Unsupported)));
    }

    /// <summary>The in-memory host distinguishes bulk actions from list reads.</summary>
    [Fact]
    public async Task Ignore_and_restore_visit_each_reason_and_report_zero_open_without_moving_rows_between_pairs()
    {
        var host = new ReleasedCommandHost([pair,TestHost.Pair("b","Pair B",@"C:\B","/B","account")]);
        foreach (var path in new[] { "a", "b" }) host.Items("p").Add(TestHost.Notice(path,path,null));
        host.Items("b").Add(TestHost.Notice("B","a",null));
        var vm = new NoticesViewModel(host,dialogs); vm.SelectedPairId=pair.Definition.Id; await vm.Load;
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Empty(vm.Rows); Assert.Equal("2 ignored · 0 open for this pair",vm.ActionText);
        vm.Ignored = true; await vm.Load; Assert.Null(vm.ActionText);
        await vm.Restore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Empty(vm.Rows); Assert.Equal("2 restored to current notices · 2 open for this pair",vm.ActionText);
        vm.SelectedPairId = "b"; await vm.Load; Assert.Null(vm.ActionText); Assert.False(Assert.Single(host.Items("b")).Hidden);
    }

    [Fact]
    public async Task Successful_notice_read_clears_only_the_read_error()
    {
        var host=new ReleasedCommandHost([pair]); host.Items(pair.Definition.Id).Add(TestHost.Notice("notice","file",null));
        var vm = new NoticesViewModel(host,dialogs); vm.ShowVisible(pair); vm.Row=host.Items(pair.Definition.Id)[0].Item;
        vm.Ignore.Execute(null); Assert.Null(vm.ErrorMessage);
        vm.Ignored=true; await vm.Load; Assert.Single(vm.Rows);
        vm.Row=vm.Rows.Single(); host.Present=false; await vm.Restore.ExecuteAsync();
        var action=vm.ErrorMessage; Assert.False(string.IsNullOrEmpty(action));
        vm.Refresh(); await vm.Load; Assert.Equal("Could not refresh notices: Sync Shark isn't running. Try again.",vm.ReadError); Assert.Single(vm.Rows);
        host.Present=true; vm.RefreshRead.Execute(null); await vm.Load; Assert.Single(vm.Rows); Assert.Null(vm.ReadError); Assert.Equal(action,vm.ErrorMessage);
    }

    [Fact]
    public async Task Notice_and_editor_share_confirmed_changes_without_touching_other_rules()
    {
        var host = new ReleasedCommandHost([pair]); host.Items(pair.Definition.Id).Add(TestHost.Notice("unchanged notice", "doc/a", null)); await host.Call("pair.setExclusion",new SetExclusion(pair.Definition.Id,[new("keep",FolderStateChange.NotSynced)])); var editor = Editor(host);
        var notices = new NoticesViewModel(host,dialogs); notices.ShowVisible(pair); notices.Row=host.Items(pair.Definition.Id)[0].Item;
        await notices.Exclude.ExecuteAsync(); Assert.Contains(host.Pairs.Single().Definition.Rules.Exclusions,e=>e.Path=="doc/a"); editor.Refresh(); await editor.LoadExclusions(); Assert.Contains(editor.ExcludedPaths,row=>row.Title=="doc/a");
        await editor.SetIncluded(pair.Definition,"local","doc/a",true); await editor.SetIncluded(pair.Definition,"remote","doc/a",true); Assert.Equal(2,host.Pairs.Single().Definition.Rules.Exclusions.Count);
        await editor.Save.ExecuteAsync(); Assert.Equal("keep",Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Path); Assert.Single(host.Items(pair.Definition.Id));
    }
    [Fact]
    public async Task Pathless_or_hidden_rows_cannot_delete_and_cancel_sends_nothing()
    {
        var host = new ReleasedCommandHost(new[] { pair }); var notices = new NoticesViewModel(host, dialogs); notices.ShowVisible(pair);
        host.Items(pair.Definition.Id).Add(TestHost.Notice("pair problem",null,null)); notices.Row = host.Items(pair.Definition.Id)[0].Item; Assert.False(notices.Retry.CanExecute(null));
        host.Items(pair.Definition.Id).Add(TestHost.Notice("versioned","file","opaque")); notices.Row = host.Items(pair.Definition.Id)[1].Item; dialogs.ConfirmResult = false;
        var before = host.Sends; notices.Delete.Execute(null); Assert.Equal(before,host.Sends); Assert.Equal(2,host.Items(pair.Definition.Id).Count);
        notices.Ignore.Execute(null); notices.Ignored = true; await notices.Load;
        notices.Row = Assert.IsType<NoticeRow>(Assert.Single(notices.ActivityRows)).Target.Item; Assert.False(notices.Delete.CanExecute(null));
        notices.Restore.Execute(null); notices.Ignored=false; await notices.Load; Assert.Equal(2,notices.Rows.Count());
    }
    [Fact]
    public void Lost_delete_is_sent_once_and_not_replayed_on_refresh()
    {
        var host = new ReleasedCommandHost(new[] {pair}); host.Items(pair.Definition.Id).Add(TestHost.Notice("refusal","file","v1")); var n = new NoticesViewModel(host,dialogs); n.ShowVisible(pair); n.Row=host.Items(pair.Definition.Id)[0].Item;
        host.LoseNextReply=true; var before=host.Sends; n.Delete.Execute(null); Assert.Equal(before+1,host.Sends); Assert.Empty(host.Items(pair.Definition.Id)); Assert.Contains("Result unknown",n.ErrorMessage);
    }
    [Theory]
    [InlineData("FileName", "File name")]
    [InlineData("FileExtension", "File extension")]
    [InlineData("FolderName", "Folder name")]
    [InlineData("FileNamePrefix", "File name prefix")]
    public void Ignore_row_displays_a_label_not_the_wire_kind(string kind, string label)
    {
        var editor = Editor(new ReleasedCommandHost([pair]));
        editor.Draft = kind + ":sample";
        Assert.Equal(label, Assert.Single(editor.IgnoreRows).Subtitle);
    }

    [Fact]
    public void Search_does_not_change_config_and_remove_cancel_does_not_dispatch()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var vm = Editor(host); vm.Search = "missing"; Assert.Empty(vm.Pairs); vm.ClearFilters.Execute(null); Assert.Single(vm.Pairs);
        dialogs.ConfirmResult=false; var before=host.Sends; vm.Remove.Execute(null); vm.ResetRoots.Execute(null); Assert.Equal(before,host.Sends); Assert.Single(host.Pairs); Assert.Contains(pair.Definition.LocalRoot,dialogs.Confirmations.Last().Message); Assert.Equal("Newest wins",dialogs.Confirmations.Last().Choices!.Differs.Text); Assert.Equal(FolderStateChange.Respect,dialogs.Confirmations.Last().Choices!.OneSide.Value);
        Assert.Equal("Accept the Configured Roots and Reset History for First Sync.",dialogs.Confirmations.Last().Title);
        Assert.StartsWith("Accept the configured roots and reset history for first sync.",dialogs.Confirmations.Last().Message);
        vm.KeepRoots.Execute(null); Assert.Equal("Accept the Configured Roots and Keep History.",dialogs.Confirmations.Last().Title);
        Assert.StartsWith("Accept the configured roots and keep history.",dialogs.Confirmations.Last().Message);
        vm.EditorChoices.Differs=vm.EditorChoices.DiffersOptions.Last(); vm.ResetRoots.Execute(null); Assert.Same(vm.EditorChoices,dialogs.Confirmations.Last().Choices);
        dialogs.ConfirmResult=true; vm.Remove.Execute(null); Assert.Empty(host.Pairs);
    }
    [Fact]
    public async Task Connect_returns_an_ID_for_Add_but_never_creates_a_pair()
    {
        var host = new ReleasedCommandHost(Array.Empty<PairInfo>()); var connections = new ConnectionsViewModel(host, new RecordingExternalActions()); connections.Connect.Execute(null);
        var id = Assert.Single(connections.Ids); Assert.Empty(host.Pairs);
        Assert.Equal(id,Assert.Single(connections.Options).Value);
        var vm = Editor(host); await vm.Add.ExecuteAsync(); Assert.Equal(id,vm.Account);
        vm.NameDraft="Sample"; dialogs.FolderToPick=AppContext.BaseDirectory; vm.BrowseLocal.Execute(null); await vm.RemoteTree.Single().Toggle.ExecuteAsync(); dialogs.ConfirmResult=false;
        var before=host.Sends; vm.Save.Execute(null); Assert.Equal(before,host.Sends); Assert.Empty(host.Pairs);
        dialogs.ConfirmResult=true; vm.Save.Execute(null); Assert.Equal(vm.Selected!.Definition.Id,Assert.Single(host.Pairs).Definition.Id); Assert.True(Assert.Single(host.Pairs).HistoryReadable);
    }
    [Fact]
    public async Task A_dirty_editor_keeps_its_target_and_guards_both_tray_repairs()
    {
        var host = TestHost.CreateHost();
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        var editor = shell.PairsPage;
        var a = editor.Selected!;
        var b = shell.Tray.Pairs.First(row => row.PairId != a.Definition.Id && !row.Status.Definition.Rules.Paused);
        editor.Draft = "FileName:pending.txt";
        var sends = host.Commands.Sends;
        editor.Selected = host.Commands.Pairs.Single(row => row.Definition.Id == b.PairId);
        editor.Search = b.Name;
        shell.Tray.SyncNowPair.Execute(b); shell.Tray.SyncAllCommand.Execute(null);
        Assert.Equal(sends, host.Commands.Sends); Assert.Equal(a.Definition.Id,editor.Selected?.Definition.Id); Assert.Empty(editor.Search);
        Assert.Equal("FileName:pending.txt", editor.Draft);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save;
        shell.Tray.SyncNowPair.Execute(b); Assert.Equal("pending.txt",Assert.Single(host.Commands.Pairs.Single(p=>p.Definition.Id==a.Definition.Id).Definition.Rules.Ignores).Value); Assert.NotNull(shell.Tray.LastOutcome);
        editor.Draft = "FileName:discard.txt"; dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard;
        shell.Tray.SyncAllCommand.Execute(null); Assert.Equal("pending.txt",Assert.Single(host.Commands.Pairs.Single(p=>p.Definition.Id==a.Definition.Id).Definition.Rules.Ignores).Value);
    }

    [Fact]
    public async Task Opening_a_pair_outside_the_account_asks_once_and_opens_it_after_save()
    {
        var host = TestHost.CreateHost();
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        var personal = host.Commands.Pairs.First(p => p.Definition.ConnectionId != TestHost.WorkAccountId);
        var work = host.Commands.Pairs.First(p => p.Definition.ConnectionId == TestHost.WorkAccountId);
        shell.SelectedAccountId = personal.Definition.ConnectionId;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.SelectPair(personal.Definition.Id);
        shell.PairsPage.Draft = "FileName:pending.txt";

        var asked = dialogs.DraftQuestions;
        await shell.ShowItemHistory(work.Definition.Id, "", false);
        Assert.Equal(asked + 1, dialogs.DraftQuestions);
        Assert.Equal(personal.Definition.ConnectionId, shell.SelectedAccountId);
        Assert.Equal(personal.Definition.Id, shell.PairsPage.Selected?.Definition.Id);

        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save;
        await shell.ShowItemHistory(work.Definition.Id, "", false);
        Assert.Equal(asked + 2, dialogs.DraftQuestions);
        Assert.Empty(shell.SelectedAccountId);
        Assert.Equal(work.Definition.Id, shell.PairsPage.Selected?.Definition.Id);
        Assert.Contains(host.Commands.Pairs.Single(p => p.Definition.Id == personal.Definition.Id).Definition.Rules.Ignores, rule => rule.Value == "pending.txt");
    }

    [Fact]
    public async Task Add_retains_its_exact_connection_across_cancel_and_disconnect()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var owner = new ConnectionsViewModel(host, new RecordingExternalActions());
        var add = new PairsViewModel(host, dialogs, new RecordingExternalActions(), owner); await add.Add.ExecuteAsync(); add.ConnectAccount.Execute(null);
        Assert.Equal(pair.Definition.ConnectionId,add.Account); var id=Assert.Single(owner.Ids,x=>x!=add.Account); add.Account=id; Assert.Single(host.Pairs);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; await add.Add.ExecuteAsync(); Assert.Contains(id, owner.Ids);
        owner.Disconnect.Execute(id); Assert.Null(owner.ErrorMessage); Assert.DoesNotContain(id, owner.Ids);
        await add.Add.ExecuteAsync(); Assert.DoesNotContain(id, owner.Ids); Assert.Contains(pair.Definition.ConnectionId, owner.Ids);
    }

    [Fact]
    public async Task Sync_all_with_every_pair_paused_explains_why_nothing_ran()
    {
        var host = new ReleasedCommandHost([pair with { Definition = pair.Definition with { Rules = pair.Definition.Rules with { Paused = true } } }]);
        Assert.Equal("No pairs are syncing",await SyncAllCoordinator.RepairSyncingPairs(host,host.Pairs)); Assert.Equal(0,host.Sends);
    }

    [Fact]
    public async Task Repair_traversal_continues_after_refusal_and_skips_paused_pair()
    {
        var second = TestHost.Pair("p2","Two","C:/sample2","/two","account"); var off = TestHost.Pair("p3","Three","C:/sample3","/three","account");
        var refusing = pair with { Definition = pair.Definition with { LastError = "Refused" } };
        var host = new ReleasedCommandHost(new[]{refusing,second,off}); await host.Call("pair.setPaused",new SetPaused(true,off.Definition.Id));
        var before=host.Sends; var result=await SyncAllCoordinator.RepairSyncingPairs(host,host.Pairs); Assert.Equal(before+2,host.Sends); Assert.Contains(pair.Definition.Name,result); Assert.Contains(second.Definition.Name,result); Assert.DoesNotContain(off.Definition.Name,result);
        var page=Editor(host); await page.SyncAll.ExecuteAsync(); Assert.Equal(pair.Definition.Name + ": Refused",page.ErrorMessage);
    }
}
