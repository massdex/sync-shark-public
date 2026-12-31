namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The pair editor on the released host: its draft, its immediate settings and the pair it keeps open.</summary>
public class PairEditorWorkspaceTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Documents", @"C:\sample", "/sample", "account");
    private readonly RecordingDialogService dialogs = new();

    /// <summary>A refresh with the same facts raises no list or selection change.</summary>
    [Fact]
    public void Equal_snapshots_leave_the_bound_list_and_selection_untouched()
    {
        var editor=TestHost.Editor(new ReleasedCommandHost([pair]), dialogs); var rows=editor.Pairs; var selected=editor.Selected;
        var changes=new List<string?>(); editor.PropertyChanged+=(_,e)=>changes.Add(e.PropertyName);
        editor.Refresh(); Assert.Same(rows,editor.Pairs); Assert.Same(selected,editor.Selected);
        Assert.DoesNotContain(nameof(editor.Pairs),changes); Assert.DoesNotContain(nameof(editor.Selected),changes);
    }

    /// <summary>Another pair's new facts update its row in place.</summary>
    [Fact]
    public async Task Other_pair_status_changes_do_not_replace_rows_or_reopen_a_closed_editor()
    {
        var other=TestHost.Pair("b","Pair B",@"C:\B","/B","account");
        var host=new ReleasedCommandHost([pair,other]);var editor=TestHost.Editor(host, dialogs);var first=editor.SelectedRow;var second=editor.Pairs[1];
        host.Items(other.Definition.Id).Add(TestHost.Notice("notice","file",null,false));editor.Refresh();
        Assert.Same(first,editor.SelectedRow);Assert.Same(second,editor.Pairs[1]);Assert.Equal(1,second.Facts.Notices);
        await editor.SelectAsync(null);host.Items(other.Definition.Id).Clear();editor.Refresh();
        Assert.Null(editor.SelectedRow);Assert.Null(editor.Selected);Assert.Equal(0,second.Facts.Notices);
    }

    /// <summary>A pair missing from one status read stays open.</summary>
    [Fact]
    public async Task Status_omission_does_not_close_the_editor()
    {
        var host=new ReleasedCommandHost([pair]); var editor=TestHost.Editor(host, dialogs); var selected=editor.Selected;
        await host.Call("pair.remove",new RemovePair(pair.Definition.Id,"now")); Assert.Empty(host.Pairs);
        editor.Refresh(); Assert.Same(selected,editor.Selected); Assert.Equal(selected,Assert.Single(editor.Pairs).Facts);
    }

    /// <summary>Presets join the draft once and are saved only by Save.</summary>
    [Fact]
    public async Task Common_rules_merge_into_the_draft_without_saving_or_duplicating_entries()
    {
        var host = new ReleasedCommandHost([pair]); var vm = TestHost.Editor(host, dialogs);
        vm.Draft = IgnoreRule.Parse("FileName:keep;FileExtension:.tmp");
        await vm.AddPreset.ExecuteAsync(ClientText.Get(ClientKey.TempRuleValues));
        Assert.Equal(IgnoreRule.Parse("FileExtension:.temp;FileExtension:.tmp;FileName:keep"), vm.Draft);
        Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
        await vm.Save.ExecuteAsync(); Assert.Equal(3, host.Pairs.Single().Definition.Rules.Ignores.Count);
    }

    /// <summary>An immediate setting leaves the draft unsaved.</summary>
    [Fact]
    public void Future_files_default_changes_without_applying_pending_ignore_rules()
    {
        var host = new ReleasedCommandHost([pair]); var vm = TestHost.Editor(host, dialogs);
        vm.Draft = IgnoreRule.Parse("FileName:pending"); vm.NewFilesOnlineOnly.Value = true;
        Assert.True(vm.NewFilesOnlineOnly.Value); Assert.True(host.Pairs.Single().Definition.Rules.NewFilesOnlineOnly);
        Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
        vm.NewFilesOnlineOnly.Value = false; Assert.False(host.Pairs.Single().Definition.Rules.NewFilesOnlineOnly);
    }

    /// <summary>Keep and Free space act on the picked path inside the pair only.</summary>
    [Fact]
    public async Task Availability_targets_the_chosen_pair_and_path_and_rejects_an_outside_file()
    {
        var host = new ReleasedCommandHost([pair]); var vm = TestHost.Editor(host, dialogs);
        dialogs.FileToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"file.txt");
        await vm.PickFile.ExecuteAsync(); await vm.KeepOnPc.ExecuteAsync();
        Assert.Equal(new Pin(pair.Definition.Id,"file.txt",true), host.LastPin);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"folder");
        await vm.PickFolder.ExecuteAsync(); await vm.FreeSpace.ExecuteAsync();
        Assert.Equal(new Pin(pair.Definition.Id,"folder",false), host.LastPin);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"other");
        await vm.BrowseLocal.ExecuteAsync();
        Assert.Equal(dialogs.FolderToPick,vm.Editing!.LocalRoot);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"..reports");
        await vm.BrowseLocal.ExecuteAsync();
        Assert.Equal(dialogs.FolderToPick,vm.Editing!.LocalRoot); Assert.False(vm.HasError);
        dialogs.FolderToPick = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(pair.Definition.LocalRoot)!,"sibling");
        await vm.BrowseLocal.ExecuteAsync();
        Assert.Equal(dialogs.FolderToPick,vm.Editing!.LocalRoot); Assert.False(vm.HasError);
        dialogs.FolderToPick = System.IO.Path.Combine(pair.Definition.LocalRoot,"other");
        await vm.BrowseLocal.ExecuteAsync(); Assert.False(vm.HasError);
        Assert.Equal("folder",vm.PathText);
        dialogs.FileToPick = @"C:\outside.txt"; await vm.PickFile.ExecuteAsync(); await vm.FreeSpace.ExecuteAsync();
        Assert.True(vm.HasError); Assert.Equal(2,host.Sends);
    }

    /// <summary>Renaming leaves the draft unsaved.</summary>
    [Fact]
    public async Task Rename_changes_the_selected_name_without_saving_pending_rules()
    {
        var host = new ReleasedCommandHost([pair]); var vm = TestHost.Editor(host, dialogs);
        vm.Draft = IgnoreRule.Parse("FileName:pending"); vm.NameDraft = "New name"; vm.Refresh();
        await vm.Rename.ExecuteAsync();
        Assert.Equal("New name", host.Pairs.Single().Definition.Name); Assert.Equal("New name", vm.Selected!.Definition.Name);
        Assert.Equal(IgnoreRule.Parse("FileName:pending"), vm.Draft); Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
    }

    /// <summary>The new name shows from the reply, before a status read brings it.</summary>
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

    /// <summary>Save sends the rules only, so a name changed elsewhere stays.</summary>
    [Fact]
    public async Task Saving_an_ignore_draft_keeps_a_concurrent_name_change()
    {
        var host = new ReleasedCommandHost([pair]); var editor = TestHost.Editor(host, dialogs);
        editor.Draft = IgnoreRule.Parse("FileName:sample");
        await host.Call("pair.update",new PairUpdate(pair.Definition.Id,Name:"Concurrent"));
        await editor.Save.ExecuteAsync();
        var saved = host.Pairs.Single().Definition;
        Assert.Equal("Concurrent",saved.Name); Assert.Equal("sample",Assert.Single(saved.Rules.Ignores).Value);
    }

    /// <summary>Each answer to the draft question does its own thing.</summary>
    [Fact]
    public async Task Dirty_cancel_discard_and_save_have_distinct_effects()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var vm = TestHost.Editor(host, dialogs);
        vm.ExplorerIcon.Value = true;
        Assert.True(host.Pairs.Single().Definition.Rules.DropboxIcon);
        Assert.True(vm.ExplorerIcon.Value); Assert.True(await vm.ResolveDraft());
        vm.Draft = IgnoreRule.Parse("FileExtension:*.TMP"); vm.ExplorerIcon.Value = false;
        Assert.False(host.Pairs.Single().Definition.Rules.DropboxIcon); Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
        var sends = host.Sends; Assert.False(await vm.ResolveDraft()); Assert.Equal(sends,host.Sends);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; Assert.True(await vm.ResolveDraft()); Assert.Empty(vm.Draft); Assert.Equal(sends,host.Sends);
        vm.Draft = IgnoreRule.Parse("FileExtension:*.TMP"); dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save; Assert.True(await vm.ResolveDraft()); Assert.Equal(IgnoreRule.Parse("FileExtension:.tmp"),vm.Draft); Assert.Equal(".tmp",Assert.Single(host.Pairs.Single().Definition.Rules.Ignores).Value);
    }

    /// <summary>Rule kinds are shown in words.</summary>
    [Theory]
    [InlineData("FileName", "File name")]
    [InlineData("FileExtension", "File extension")]
    [InlineData("FolderName", "Folder name")]
    [InlineData("FileNamePrefix", "File name prefix")]
    public void Ignore_row_displays_a_label_not_the_wire_kind(string kind, string label)
    {
        var editor = TestHost.Editor(new ReleasedCommandHost([pair]), dialogs);
        editor.Draft = IgnoreRule.Parse(kind + ":sample");
        Assert.Equal(label, Assert.Single(editor.IgnoreRows).Subtitle);
    }

    /// <summary>Search and a cancelled question send nothing.</summary>
    [Fact]
    public void Search_does_not_change_config_and_remove_cancel_does_not_dispatch()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var vm = TestHost.Editor(host, dialogs); vm.Search = "missing"; Assert.Empty(vm.Pairs); vm.ClearFilters.Execute(null); Assert.Single(vm.Pairs);
        dialogs.ConfirmResult=false; var before=host.Sends; vm.Remove.Execute(null); vm.ResetRoots.Execute(null); Assert.Equal(before,host.Sends); Assert.Single(host.Pairs); Assert.Contains(pair.Definition.LocalRoot,dialogs.Confirmations.Last().Message); Assert.Equal("Newest wins",dialogs.Confirmations.Last().Choices!.Differs.Text); Assert.Equal(FolderStateChange.Respect,dialogs.Confirmations.Last().Choices!.OneSide.Value);
        Assert.Equal("Accept Folders and Start a New First Sync",dialogs.Confirmations.Last().Title);
        Assert.StartsWith("Accept Folders and Start a New First Sync…",dialogs.Confirmations.Last().Message);
        vm.KeepRoots.Execute(null); Assert.Equal("Accept Folders and Keep History",dialogs.Confirmations.Last().Title);
        Assert.StartsWith("Accept Folders and Keep History…",dialogs.Confirmations.Last().Message);
        vm.EditorChoices.Differs=vm.EditorChoices.DiffersOptions.Last(); vm.ResetRoots.Execute(null); Assert.Same(vm.EditorChoices,dialogs.Confirmations.Last().Choices);
        dialogs.ConfirmResult=true; vm.Remove.Execute(null); Assert.Empty(host.Pairs);
    }

    /// <summary>Signing in supplies the account; only a confirmed Save creates the pair.</summary>
    [Fact]
    public async Task Connect_returns_an_ID_for_Add_but_never_creates_a_pair()
    {
        var host = new ReleasedCommandHost(Array.Empty<PairInfo>()); var connections = new ConnectionsViewModel(host, new RecordingExternalActions()); connections.Connect.Execute(null);
        var id = Assert.Single(connections.Ids); Assert.Empty(host.Pairs);
        Assert.Equal(id,Assert.Single(connections.Options).Value);
        var vm = TestHost.Editor(host, dialogs); await vm.Add.ExecuteAsync(); Assert.Equal(id,vm.Account);
        vm.NameDraft="Sample"; dialogs.FolderToPick=AppContext.BaseDirectory; vm.BrowseLocal.Execute(null); await vm.Folders.RemoteTree.Single().Toggle.ExecuteAsync(); dialogs.ConfirmResult=false;
        var before=host.Sends; vm.Save.Execute(null); Assert.Equal(before,host.Sends); Assert.Empty(host.Pairs);
        dialogs.ConfirmResult=true; vm.Save.Execute(null); Assert.Equal(vm.Selected!.Definition.Id,Assert.Single(host.Pairs).Definition.Id); Assert.True(Assert.Single(host.Pairs).HistoryReadable);
    }

    /// <summary>A pair being added keeps the account it was started with.</summary>
    [Fact]
    public async Task Add_retains_its_exact_connection_across_cancel_and_disconnect()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var owner = new ConnectionsViewModel(host, new RecordingExternalActions(), dialogs: dialogs);
        var add = new PairsViewModel(host, dialogs, new RecordingExternalActions(), owner); await add.Add.ExecuteAsync(); add.ConnectAccount.Execute(null);
        Assert.Equal(pair.Definition.ConnectionId,add.Account); var id=Assert.Single(owner.Ids,x=>x!=add.Account); add.Account=id; Assert.Single(host.Pairs);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; await add.Add.ExecuteAsync(); Assert.Contains(id, owner.Ids);
        owner.Disconnect.Execute(id); Assert.Null(owner.ErrorMessage); Assert.DoesNotContain(id, owner.Ids);
        await add.Add.ExecuteAsync(); Assert.DoesNotContain(id, owner.Ids); Assert.Contains(pair.Definition.ConnectionId, owner.Ids);
    }
}
