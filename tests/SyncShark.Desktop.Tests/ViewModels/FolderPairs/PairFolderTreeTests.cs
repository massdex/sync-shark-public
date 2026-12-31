using Kept = SyncShark.Core.Contracts.Kept;
using PathNames = SyncShark.Core.Contracts.PathNames;
using TextKey = SyncShark.Core.Contracts.TextKey;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>The editor's two folder trees: listing, ticks, search and new folders.</summary>
public sealed class PairFolderTreeTests
{
    /// <summary>Checks an unsaved Dropbox tree lists files below a ticked folder.</summary>
    [Fact]
    public async Task An_unsaved_Dropbox_tree_lists_files_below_a_ticked_folder()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.BrowseLocal.ExecuteAsync();
        { var root = page.Folders.RemoteTree.Single(); await root.Load.ExecuteAsync(); await root.Nodes.First(n=>n is {IsFile:false})!.Toggle.ExecuteAsync(); }
        var remote = Assert.Single(page.Folders.RemoteTree); await remote.Load.ExecuteAsync();
        var chosen=remote.Nodes.First(n=>n!.Included==true)!; await chosen.Load.ExecuteAsync(); Assert.Contains(chosen.Nodes, n => n?.IsFile == true);
    }

    /// <summary>Checks this case: including child stages only its path and confirm sends one batch.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Including_child_stages_only_its_path_and_confirm_sends_one_batch(bool confirm)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("Parent")]}};
        var host=new SelectionHost(pair,"ok","ok");
        var vm=Page(host,new RecordingDialogService {ConfirmResult=confirm});
        await Click(vm,"local","Parent/A");
        await Click(vm,"remote","Parent/A");
        Assert.Empty(host.Reads); Assert.Empty(host.Batches); await vm.Save.ExecuteAsync();
        Assert.True(host.Batches[0].Preview); Assert.Equal(confirm?2:1,host.Batches.Count);
        var row=Assert.Single(host.Batches.Last().Rows); Assert.Equal("Parent/A",row.Path); Assert.Equal("synced",row.State);
        Assert.Equal("newest",row.Differs); Assert.Equal(FolderStateChange.Respect,row.OneSide); Assert.Equal(!confirm,host.Batches.Last().Preview);
    }

    /// <summary>Ticking a left-out Drive folder again offers and sends only a policy that Drive supports.</summary>
    [Fact]
    public async Task A_Drive_folder_ticked_again_offers_no_Respect_Deletes()
    {
        var pair = Views.PairsPageTests.ServicePair(true).Definition;
        var host = new SelectionHost(pair with { Rules = pair.Rules with { Exclusions = [new("Photos")] } }, ApiResult.Ok, ApiResult.Ok);
        var dialogs = new RecordingDialogService();
        var page = Page(host, dialogs);
        await Click(page, "local", "Photos");
        await Click(page, "remote", "Photos");
        FolderChangeRow? shown = null;
        dialogs.EditFolders = form =>
        {
            shown = form.Rows.Single();
            return true;
        };
        await page.Save.ExecuteAsync();
        Assert.False(page.HasError, page.ErrorMessage);
        Assert.NotNull(shown);
        Assert.True(shown.ShowChoices);
        Assert.Equal([FolderStateChange.Keep, FolderStateChange.Match], shown.Choices.OneSideOptions.Select(o => o.Value).Order());
        Assert.Equal([true, false], host.Batches.Select(batch => batch.Preview));
        Assert.All(host.Batches, batch => Assert.Equal(FolderStateChange.Keep, Assert.Single(batch.Rows).OneSide));
    }

    /// <summary>Checks this case: Pc only save failure shows the requirement and host reason and keeps the draft.</summary>
    [Theory, InlineData(ApiResult.Refused), InlineData(ApiResult.Failed)]
    public async Task Pc_only_save_failure_shows_the_host_reason_and_keeps_the_draft(string status)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        const string reason="Could not read Photos/example.txt on this PC. Access denied.";
        var host=new SelectionHost(pair,"ok","ok") {SaveReply=new(status,Reason:reason)};
        var editor=Page(host,new RecordingDialogService());
        await Click(editor,"local","Photos"); await editor.Save.ExecuteAsync();
        Assert.Equal("Pair A: "+reason,editor.ErrorMessage);
        Assert.Empty(editor.Selected!.Definition.Rules.Exclusions); Assert.False(editor.Tick(pair,"Photos","local"));
        Assert.Collection(host.Batches,b=>Assert.True(b.Preview),b=>{Assert.False(b.Preview);Assert.Equal(FolderStateChange.PcOnly,Assert.Single(b.Rows).State);});
    }

    /// <summary>Checks this case: expanded branch keeps children and retries its own read.</summary>
    [Fact]
    public async Task Expanded_branch_keeps_children_and_retries_its_own_read()
    {
        var (pair, host, vm) = SelectionPage();
        var root=new FolderNode(vm,pair,"remote",pair.RemoteRoot,"Folder",true); var pending=new TaskCompletionSource<ApiResult>(); host.ChildReply=()=>pending.Task;
        root.Expanded=true; Assert.Null(Assert.Single(root.Nodes)); Assert.True(root.Load.IsExecuting);
        pending.SetResult(new ApiResult(ApiResult.Partial)); await Task.Yield();
        Assert.True(root.Expanded); Assert.True(root.HasError); Assert.Equal(pair.Id,vm.Selected!.Definition.Id);
        pending=new(); var retry=root.Load.ExecuteAsync(); Assert.True(root.Load.IsExecuting); pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("x.txt",false)})); await retry;
        var file=Assert.Single(root.Nodes); Assert.Equal("x.txt",file!.FileName); Assert.False(root.HasError);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("x.txt",false),new("bad/name",false)})); vm.Folders.NewListingSnapshot(); await root.Load.ExecuteAsync();
        Assert.False(root.HasError); Assert.Same(file,Assert.Single(root.Nodes)); Assert.Equal(Enumerable.Repeat(new FolderChildren(pair.Id,"remote","",Paged:true,SingleSide:true),3),host.Reads); Assert.Empty(host.Batches);
    }

    /// <summary>Checks this case: duplicate stored paths stage one rejoin and leave ignore rules independent.</summary>
    [Fact]
    public async Task Duplicate_stored_paths_stage_one_rejoin_and_leave_ignore_rules_independent()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("dir"),new("DIR")]}};
        var host=new SelectionHost(pair,"ok","ok");
        var vm=Page(host,new RecordingDialogService());
        await vm.LoadExclusions(); await Assert.Single(vm.ExcludedPaths).PrimaryCommand.ExecuteAsync(); Assert.Empty(host.Batches);
        await vm.Discard.ExecuteAsync(); await vm.Save.ExecuteAsync(); Assert.Empty(host.Batches);
        Views.IgnoreEditorTests.Type(vm, new(IgnoreRule.KindName.FileName, "test")); await vm.AddRule.ExecuteAsync(); await Assert.Single(vm.IgnoreRows).PrimaryCommand.ExecuteAsync(); Assert.Empty(vm.IgnoreRows); Assert.Empty(host.Updates);
    }

    /// <summary>Checks this case: pair tree groups by kind and sorts numbers like Explorer.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pair_tree_groups_by_kind_and_sorts_numbers_like_Explorer(bool local)
    {
        var (pair, host, vm) = SelectionPage();
        var root=new FolderNode(vm,pair,local?"local":"remote",local?pair.LocalRoot:pair.RemoteRoot,"Folder",true); var pending=new TaskCompletionSource<ApiResult>();host.ChildReply=()=>pending.Task;
        var loading=root.Load.ExecuteAsync(); Assert.True(root.Loading);
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("File 10",false),new("Set 10",true),new("File 2",false),new("Set 2",true)}));
        await loading;Assert.False(root.Loading);
        Assert.Equal(new[]{"Set 2","Set 10","File 2","File 10"},root.Nodes.Select(n=>n!.Name));
    }

    /// <summary>Checks this case: Dropbox picker searches folder descendants and restores the root when cleared.</summary>
    [Fact]
    public async Task Dropbox_picker_searches_folder_descendants_and_restores_the_root_when_cleared()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account");
        var host=new ReleasedCommandHost([pair]); var external=new RecordingExternalActions();
        using var shell=new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(TestHost.CreateHost(),new SynchronousDispatcher(),new RecordingDialogService(),external,host);
        var browser=shell.PairsPage.Folders.Browser!; var root=browser.Roots.Single();browser.Search="Documents"; await browser.SubmitSearch.ExecuteAsync();
        Assert.Equal("Documents",Assert.Single(browser.Roots).RelativePath);
        browser.Search="missing"; await browser.SubmitSearch.ExecuteAsync(); Assert.Empty(browser.Roots);Assert.NotNull(browser.Empty);
        browser.Search="";Assert.Same(root,browser.Roots.Single());Assert.True(root.Expanded);
    }

    /// <summary>A PC query reuses the already listed rows without any host reads.</summary>
    [Fact]
    public async Task Pc_filter_only_matches_listed_folders() {
        var host=new RecordingHost(ReleasedCommandHost.Sample()); var page=Page(host,new RecordingDialogService()); await page.Add.ExecuteAsync();
        var browser=page.Folders.PcBrowser!; var root=browser.Roots.First(); await root.OpenChildren(); var folder=root.Nodes.OfType<FolderNode>().First(n=>!n.IsFile);
        var before=host.Sent.Count; browser.Search=folder.Name; Assert.Contains(folder,browser.Roots);
        await browser.ClearFilters.ExecuteAsync(); Assert.Contains(root,browser.Roots); Assert.Equal(before,host.Sent.Count);
    }

    /// <summary>Checks search results toggle the inline ticks and create children at the account address.</summary>
    [Fact]
    public async Task Search_results_toggle_the_inline_ticks_and_create_children_at_the_account_address() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Documents","account");
        var host=new RecordingHost(new ReleasedCommandHost([pair])); var page=Page(host,new RecordingDialogService()); page.SelectPair("p");
        var browser=page.Folders.Browser!; browser.Search="Documents"; await browser.SubmitSearch.ExecuteAsync(); var match=Assert.Single(browser.Roots);
        Assert.True(match.Included); await browser.NewFolder.ExecuteAsync(match);
        Assert.Equal(new CreateFolder("account","/Documents","New folder"),Assert.Single(host.Sent.OfType<CreateFolder>()));
        await match.Toggle.ExecuteAsync(); browser.Search=""; var root=Assert.Single(browser.Roots); await root.Load.ExecuteAsync();
        Assert.False(root.Nodes.Single(n=>n!.Name==match.Name)!.Included);
    }

    /// <summary>Checks creating a folder relists its expanded parent and shows the new child.</summary>
    [Fact]
    public async Task Creating_a_folder_relists_its_expanded_parent_and_displays_the_new_child() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account").Definition;
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok); var page=Page(host,new RecordingDialogService()); page.SelectPair(pair.Id);
        var root=page.Folders.RemoteTree.Single(); root.Expanded=true;
        var reads=host.Reads.Count(r=>r.Side=="remote" && r.Path==""); Assert.True(reads>0);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new(host.Created??"Other",true)}));
        await page.Folders.Browser!.NewFolder.ExecuteAsync(root);
        Assert.Equal(reads+1,host.Reads.Count(r=>r.Side=="remote" && r.Path==""));
        var child=Assert.Single(root.Nodes)!; Assert.Equal("New folder",child.Name); Assert.NotNull(child.Edit);
        await child.Edit!.Cancel.ExecuteAsync(); Assert.Null(child.Edit); Assert.Equal("New folder",host.Created);
    }

    /// <summary>Refresh Folders, and Retry at a folder, leave one line without the folder; opening a folder leaves none.</summary>
    [Fact]
    public async Task A_press_that_reads_folders_leaves_one_line() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account").Definition;
        var page=Page(new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok),new RecordingDialogService()); page.SelectPair(pair.Id);
        var root=page.Folders.RemoteTree.Single();
        await FailureLog.Presses(()=>{ root.Expanded=true; }); await FailureLog.Presses(()=>root.OpenChildren());
        await FailureLog.Presses(()=>root.Load.ExecuteAsync(),nameof(ClientKey.Retry));
        await FailureLog.Presses(()=>page.Folders.Browser!.Refresh.ExecuteAsync(root),nameof(ClientKey.RefreshFolders));
    }

    /// <summary>Checks focused Cancel restores a saved pair's existing staged ticks.</summary>
    [Fact]
    public async Task Focused_Cancel_restores_a_saved_pairs_preexisting_staged_ticks() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account");
        var page=Page(new ReleasedCommandHost([pair]),new RecordingDialogService()); page.SelectPair("p");
        var root=page.Folders.RemoteTree.Single(); await root.Load.ExecuteAsync();
        var first=root.Nodes.First()!; var second=root.Nodes.Last()!;
        await first.Toggle.ExecuteAsync(); Assert.False(first.Included); Assert.True(second.Included);
        var cancel=page.Folders.UndoFocusedTicks(); await first.Toggle.ExecuteAsync(); await second.Toggle.ExecuteAsync();
        Assert.True(first.Included); Assert.False(second.Included);
        cancel(); Assert.False(first.Included); Assert.True(second.Included);
    }

    /// <summary>Checks Cancel restores the selection error shown before the window opened.</summary>
    [Fact]
    public async Task Cancel_restores_the_selection_error_shown_before_the_window_opened() {
        var page=Page(ReleasedCommandHost.Sample(),new RecordingDialogService()); await page.Add.ExecuteAsync();
        var before=page.ErrorMessage; var cancel=page.Folders.UndoFocusedTicks();
        foreach(var path in new[]{@"C:\Folder",@"D:\Folder"}) await page.Folders.ExplorerToggle("local",path,false,()=>false);
        Assert.NotEqual(before,page.ErrorMessage); cancel(); Assert.Equal(before,page.ErrorMessage);
    }

    private static readonly string Reserved=IgnoreRule.Reserved.Value;

    /// <summary>In a saved pair the reserved folder opens and shows its tick, but the tick cannot change, also in a search result. A file of that name, a folder whose name only begins the same and the pair's own folder keep theirs.</summary>
    [Theory, InlineData("local"), InlineData("remote")]
    public async Task The_reserved_folder_opens_but_its_tick_is_disabled(string side) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition; var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok);
        var page=Page(host,new RecordingDialogService()); page.SelectPair(pair.Id); await page.LoadExclusions();
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new(Reserved.ToUpperInvariant(),true),new(Reserved+" 2",true)}));
        var top=Top(page,side); await top.Load.ExecuteAsync(); var folder=top.Nodes[0]!; var like=top.Nodes[1]!;
        Assert.True(folder.Included); Assert.False(folder.Toggle.CanExecute(null)); Assert.True(like.Toggle.CanExecute(null)); Assert.True(top.Toggle.CanExecute(null));
        await folder.Toggle.ExecuteAsync(); Assert.True(folder.Included); Assert.False(page.Edited);
        await folder.OpenChildren(); Assert.Equal(2,folder.Nodes.Length);
        string root=side=="local" ? pair.LocalRoot : pair.RemoteRoot, outside=side=="local" ? @"C:\" : "/";
        FolderNode Node(string parent,string path,string label,bool isFolder) => new(page,pair,side,FolderSelection.Child(side,parent,path),label,isFolder);
        Assert.False(Node(FolderSelection.Child(side,root,"Docs"),Reserved,"Found",true).Toggle.CanExecute(null));
        Assert.True(Node(root,Reserved,Reserved,false).Toggle.CanExecute(null)); Assert.True(Node(outside,Reserved,Reserved,true).Toggle.CanExecute(null));
        // While other folders are being chosen for the pair, the folder can be picked like any other.
        bool? offered=null; folder.Toggle.CanExecuteChanged+=(_,_)=>offered=folder.Toggle.CanExecute(null);
        page.Folders.PickRoot(side,FolderSelection.Child(side,outside,"Other")); top.NotifyState(); Assert.True(offered);
    }

    /// <summary>A tick on the folder above it takes a left-out reserved folder along, as it does one that a rule of the user hides.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_tick_on_the_folder_above_takes_the_reserved_folder_along(bool reserved) {
        var leaf=reserved ? Reserved : "cache";
        var saved=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account"); var path="Docs/"+leaf;
        saved=saved with {Definition=saved.Definition with {Rules=saved.Definition.Rules with {Exclusions=[new(path)],Ignores=[new(IgnoreRule.KindName.FolderName,"cache")]}}};
        var page=Page(new ReleasedCommandHost([saved]),new RecordingDialogService()); await page.LoadExclusions(); var pair=page.Selected!.Definition;
        Assert.False(page.Tick(pair,path,"local")); Assert.Null(page.Tick(pair,"Docs","local"));
        await Click(page,"local","Docs"); Assert.True(page.Tick(pair,path,"local")); Assert.True(page.Edited);
    }

    // The row of the pair's own folder on one side.
    private static FolderNode Top(PairsViewModel page,string side) {
        var pair=page.Selected!.Definition; return new(page,pair,side,side=="local" ? pair.LocalRoot : pair.RemoteRoot,"Folder",true);
    }

    /// <summary>The top row follows an unsaved tick on its own side; a click on the dash ticks everything, a second one unticks everything, and Undo goes back step by step.</summary>
    [Theory, InlineData("local","remote"), InlineData("remote","local")]
    public async Task The_top_row_follows_an_unsaved_tick_and_a_click_on_it_takes_that_along(string side,string other) {
        var page=Page(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]),new RecordingDialogService());
        var pair=page.Selected!.Definition; var top=Top(page,side); var opposite=Top(page,other); Assert.True(top.Included);
        await Click(page,side,"Photos"); Assert.Null(top.Included); Assert.True(opposite.Included);
        var first=page.Folders.UndoFocusedTicks(); await top.Toggle.ExecuteAsync();
        Assert.True(top.Included); Assert.True(opposite.Included); Assert.True(page.Tick(pair,"Photos",side));
        Assert.False(page.Edited); Assert.False(page.Folders.ProjectUnchanged); Assert.Same(pair,page.Editing);
        var second=page.Folders.UndoFocusedTicks(); await top.Toggle.ExecuteAsync();
        Assert.False(top.Included); Assert.True(opposite.Included); Assert.NotSame(pair,page.Editing);
        second(); Assert.True(top.Included); Assert.Same(pair,page.Editing);
        first(); Assert.Null(top.Included); Assert.True(opposite.Included); Assert.False(page.Tick(pair,"Photos",side)); Assert.True(page.Edited);
    }

    /// <summary>Unsaved ticks on both sides: a click on one side's dash leaves the other side's ticks, and Save asks for those alone.</summary>
    [Fact]
    public async Task A_click_on_the_top_row_leaves_the_unsaved_ticks_of_the_other_side() {
        FolderChangeRow? row=null; var dialogs=new RecordingDialogService {EditFolders=form=>{ row=Assert.Single(form.Rows); return false; }};
        var page=Page(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]),dialogs); var local=Top(page,"local"); var remote=Top(page,"remote");
        await Click(page,"local","Photos"); await Click(page,"remote","Documents"); Assert.Null(local.Included); Assert.Null(remote.Included);
        await local.Toggle.ExecuteAsync(); Assert.True(local.Included); Assert.Null(remote.Included);
        await page.Save.ExecuteAsync(); Assert.Equal(("Documents",FolderStateChange.DropboxOnly),(row!.Path,row.Outcome.Value));
        Assert.True(local.Included); Assert.Null(remote.Included);
    }

    /// <summary>The top row keeps its dash until the last unsaved change below it is taken back.</summary>
    [Fact]
    public async Task The_top_row_keeps_its_dash_until_the_last_unsaved_change_is_taken_back() {
        var page=Page(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]),new RecordingDialogService()); var top=Top(page,"local");
        await Click(page,"local","Photos"); await Click(page,"local","Documents"); Assert.Null(top.Included);
        await Click(page,"local","Photos"); Assert.Null(top.Included);
        await Click(page,"local","Documents"); Assert.True(top.Included); Assert.False(page.Edited);
    }

    /// <summary>A folder saved as left out on one side is a dash on that side only; a click on it leaves something to save, and Undo brings the dash back.</summary>
    [Fact]
    public async Task A_saved_partial_pair_shows_the_dash_on_its_own_side() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        pair=pair with {Definition=pair.Definition with {Rules=pair.Definition.Rules with {Exclusions=[new("Photos",global::SyncShark.Core.Contracts.Kept.Local)]}}};
        var page=Page(new ReleasedCommandHost([pair]),new RecordingDialogService()); await page.LoadExclusions();
        Assert.Null(Top(page,"local").Included); Assert.True(Top(page,"remote").Included);
        await Top(page,"local").Toggle.ExecuteAsync(); Assert.True(Top(page,"local").Included); Assert.True(page.Edited); Assert.True(page.EditsAllowed);
        await page.Discard.ExecuteAsync(); Assert.Null(Top(page,"local").Included); Assert.True(Top(page,"remote").Included);
    }

    // A pair with one folder kept on this PC and one kept in Dropbox; what its Save asks for is collected, and never sent.
    private static (PairsViewModel Page,HashSet<(string,string)> Asked) Partial() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        pair=pair with {Definition=pair.Definition with {Rules=pair.Definition.Rules with {Exclusions=[new("Photos",global::SyncShark.Core.Contracts.Kept.Local),new("Documents",global::SyncShark.Core.Contracts.Kept.Remote)]}}};
        var asked=new HashSet<(string,string)>();
        var dialogs=new RecordingDialogService {EditFolders=form=>{ asked.UnionWith(form.Rows.Select(row=>(row.Path,row.Outcome.Value))); return false; }};
        return (Page(new ReleasedCommandHost([pair]),dialogs),asked);
    }

    /// <summary>After a click on the top row a file is unticked: the box shows it, and Save asks for both.</summary>
    [Fact]
    public async Task A_file_unticked_after_a_click_on_the_top_row_is_saved_with_it() {
        var (page,asked)=Partial(); await page.LoadExclusions(); await Top(page,"local").Toggle.ExecuteAsync();
        var file=new FolderNode(page,page.Selected!.Definition,"local",@"C:\Folder\a.txt","a.txt",false); Assert.True(file.Included);
        await file.Toggle.ExecuteAsync(); Assert.False(file.Included); Assert.Null(Top(page,"local").Included);
        await page.Save.ExecuteAsync();
        Assert.True(asked.SetEquals([("a.txt",FolderStateChange.PcOnly),("Photos",FolderStateChange.Synced)]),string.Join(" ",asked));
    }

    /// <summary>After a click on one side's top row the other side's exclusion is synced again from the list: Save asks for both.</summary>
    [Fact]
    public async Task Sync_again_after_a_click_on_the_top_row_is_saved_with_it() {
        var (page,asked)=Partial(); await page.LoadExclusions(); await Top(page,"local").Toggle.ExecuteAsync(); Assert.Null(Top(page,"remote").Included);
        await page.ExcludedPaths.Single(rule=>rule.Title=="Documents").PrimaryCommand.ExecuteAsync(); Assert.True(Top(page,"remote").Included);
        await page.Save.ExecuteAsync();
        Assert.True(asked.SetEquals([("Documents",FolderStateChange.Synced),("Photos",FolderStateChange.Synced)]),string.Join(" ",asked));
    }

    /// <summary>Two folders ticked in an unticked pair make its folder the synced one again, with the rest unticked. The file and the other edits become available again.</summary>
    [Fact]
    public async Task Choosing_the_pairs_folder_again_allows_file_name_and_ignore_edits() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition; var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok);
        var page=Page(host,new RecordingDialogService()); page.SelectPair(pair.Id);
        // The file's row is one that the page's own tree has listed: the page tells it of every change.
        async Task<FolderNode> Listed(FolderNode parent,FolderChild row) { host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new[]{row})); await parent.Load.ExecuteAsync(); return Assert.Single(parent.Nodes)!; }
        var folder=await Listed(page.Folders.LocalTree.Single(n=>n.Name==@"C:\"),new("Folder",true));
        var file=await Listed(folder,new("a.txt",false)); Assert.True(file.Toggle.CanExecute(null));
        bool? offered=null; file.Toggle.CanExecuteChanged+=(_,_)=>offered=file.Toggle.CanExecute(null);
        bool? bound=null; page.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(page.EditsAllowed)) bound=page.EditsAllowed; };
        await PickTwo(page,"local");
        Assert.Same(pair,page.Editing); Assert.True(page.Folders.ProjectUnchanged); Assert.Null(Top(page,"local").Included); Assert.False(file.Included);
        Assert.True(offered); Assert.True(bound);
        page.NameDraft="Renamed"; await page.Rename.ExecuteAsync(); page.Refresh();
        Assert.Equal("Renamed",Assert.Single(host.Updates).Name); Assert.False(file.Included);
        Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "skip")); await page.AddRule.ExecuteAsync(); Assert.Equal(IgnoreRule.Parse("FileName:skip"),page.Draft);
        await file.Toggle.ExecuteAsync(); Assert.True(file.Included); Assert.Empty(host.Batches);
        await page.Save.ExecuteAsync(); Assert.Equal("skip",Assert.Single(host.Updates.Last().Ignores!).Value);
        Assert.Empty(host.Batches);
        await page.Discard.ExecuteAsync(); await PickTwo(page,"local");
        await Top(page,"local").Toggle.ExecuteAsync();
        Assert.True(offered); Assert.True(bound); Assert.True(file.Included); Assert.False(page.Edited);
    }

    private static async Task PickTwo(PairsViewModel page,string side,bool pickX=false) {
        await page.LoadExclusions(); var top=Top(page,side);
        if(top.Included==null) await top.Toggle.ExecuteAsync();
        await top.Toggle.ExecuteAsync();
        await Click(page,side,pickX ? "X" : "Photos"); await Click(page,side,"Documents");
        Assert.Null(top.Included);
    }

    /// <summary>After picking siblings, a click on a reappeared folder keeps the opposite tick even when Save repeats its stored rule.</summary>
    [Theory]
    [InlineData("local","remote",Kept.Local,false,FolderStateChange.Synced)]
    [InlineData("remote","local",Kept.Remote,false,FolderStateChange.Synced)]
    [InlineData("local","remote",Kept.Remote,false,FolderStateChange.DropboxOnly)]
    [InlineData("remote","local",Kept.Local,false,FolderStateChange.PcOnly)]
    [InlineData("local","remote",Kept.Local,true,FolderStateChange.PcOnly)]
    [InlineData("remote","local",Kept.Remote,true,FolderStateChange.DropboxOnly)]
    public async Task Clicking_a_reappeared_folder_after_two_picks_preserves_the_other_tick(string side,string other,Kept kept,bool picked,string expected) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("X",kept)]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:true)}));
        var page=Page(host,new RecordingDialogService {ConfirmResult=false}); await PickTwo(page,side,picked);
        var top=Top(page,side); var opposite=Top(page,other); await top.Load.ExecuteAsync(); await opposite.Load.ExecuteAsync();
        var folder=Assert.Single(top.Nodes)!; var across=Assert.Single(opposite.Nodes)!;
        var otherTick=picked || expected==FolderStateChange.Synced;
        Assert.Equal(picked,folder.Included); Assert.Equal(otherTick,across.Included);
        await folder.Toggle.ExecuteAsync();
        Assert.Equal(!picked,folder.Included); Assert.Equal(otherTick,across.Included);
        await page.Save.ExecuteAsync();
        Assert.Contains(Assert.Single(host.Batches).Rows,row=>row.Path=="X" && row.State==expected);
    }

    /// <summary>Every stored rule, ticks before the click, clicked side, and whether the ticks before it were made at the pair's own folder.</summary>
    public static IEnumerable<object?[]> Clicks() =>
        from kept in new Kept?[] {Kept.Local,Kept.Remote,Kept.Both,null} from before in new[]{"--","-x","x-","xx"} from side in new[]{"local","remote"} from picked in new[]{false,true}
        select new object?[]{kept,before,side,picked};

    /// <summary>A click on a folder that both sides hold changes the tick it was made on and no other, and Save sends the state that the ticks then show. A copy that came
    /// back beside a one-side rule is answered by any click, also by one that leads to the stored rule or to Not synced.</summary>
    [Theory, MemberData(nameof(Clicks))]
    public async Task A_click_is_shown_and_sent_whatever_was_stored_and_ticked_before(Kept? kept,string before,string side,bool picked) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition; var appeared=kept is Kept.Local or Kept.Remote;
        if(kept is {} rule) pair=pair with {Rules=pair.Rules with {Exclusions=[new("X",rule)]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok) {ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:appeared)}))};
        var page=Page(host,new RecordingDialogService {ConfirmResult=false}); await page.LoadExclusions(); string[] sides=["local","remote"];
        if(picked) foreach(var (one,tick) in sides.Zip(before)) {
            var top=Top(page,one); while(top.Included!=false) await top.Toggle.ExecuteAsync();
            foreach(var folder in tick=='x' ? new[]{"X","Documents"} : ["Documents","Photos"]) await Click(page,one,folder);
        }
        Assert.Equal(picked,page.Folders.ProjectUnchanged);
        var nodes=new List<FolderNode>(); foreach(var one in sides) { var top=Top(page,one); await top.Load.ExecuteAsync(); nodes.Add(Assert.Single(top.Nodes)!); }
        if(!picked) foreach(var (node,tick) in nodes.Zip(before)) if(node.Included!=(tick=='x')) await node.Toggle.ExecuteAsync();
        string Shown()=>string.Concat(nodes.Select(node=>node.Included switch {true=>'x',false=>'-',null=>'?'})); Assert.Equal(before,Shown());
        var clicked=Array.IndexOf(sides,side); await nodes[clicked].Toggle.ExecuteAsync(); var shown=Shown();
        await page.Save.ExecuteAsync(); var sent=host.Batches.SelectMany(batch=>batch.Rows).SingleOrDefault(row=>row.Path=="X")?.State;
        string Flip(char tick)=>tick=='x' ? "-" : "x"; var after=clicked==0 ? Flip(before[0])+before[1] : before[0]+Flip(before[1]);
        var state=after switch {"--"=>FolderStateChange.NotSynced,"-x"=>FolderStateChange.PcOnly,"x-"=>FolderStateChange.DropboxOnly,_=>FolderStateChange.Synced};
        Assert.Equal((after,appeared || state!=(kept is {} own ? FolderDraft.StoredState(new("X",own)) : FolderStateChange.Synced) ? state : null),(shown,sent));
    }

    /// <summary>A folder kept on one side holds a folder whose copy came back, and which the user keeps on its stored side: the rows that take the outer folder's place still answer for it, however deep it lies.</summary>
    [Theory]
    [InlineData("P/X","local",Kept.Remote,FolderStateChange.PcOnly,FolderStateChange.DropboxOnly)]
    [InlineData("P/X","remote",Kept.Local,FolderStateChange.DropboxOnly,FolderStateChange.PcOnly)]
    [InlineData("P/Q/X","local",Kept.Remote,FolderStateChange.PcOnly,FolderStateChange.DropboxOnly)]
    [InlineData("P/Q/X","remote",Kept.Local,FolderStateChange.DropboxOnly,FolderStateChange.PcOnly)]
    public async Task An_answer_that_repeats_its_rule_is_sent_from_a_folder_that_the_save_opens(string path,string side,Kept kept,string outer,string answer) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition; var index=FolderDraft.Index([new(path,kept)]);
        var draft=new FolderDraft(); draft.Load(index.States,index.Below); draft.Stage("P",outer);
        foreach(var clicked in new[]{side,side=="local" ? "remote" : "local"}) draft.Toggle(clicked,path,true);
        Assert.Equal(answer,draft.Staged[path]);
        // Each folder on the way down holds the next one and a folder that nobody clicked.
        var way=PathNames.Ancestors(path).Prepend(path).ToArray();
        var rows=await draft.Rows(pair,(one,address)=>{
            var folder=FolderSelection.Relative(one,one=="local" ? pair.LocalRoot : pair.RemoteRoot,address)!;
            return Task.FromResult<FolderChild[]>([new(PathNames.Name(way.Single(item=>PathNames.Parent(item)==folder)),true,Appeared:PathNames.Parent(path)==folder),new("Y",true)]);
        });
        Assert.Equal(PathNames.Ancestors(path).Select(folder=>(folder+"/Y",outer)).Append((path,answer)).Order(),rows.Select(row=>(row.Key,row.Value)).Order());
    }

    /// <summary>Search and tree share ticks before and after each click, through confirmation.</summary>
    [Theory]
    [InlineData(FolderStateChange.DropboxOnly,"remote",true,FolderStateChange.PcOnly)]
    [InlineData(FolderStateChange.DropboxOnly,"remote",false,FolderStateChange.PcOnly)]
    [InlineData(FolderStateChange.PcOnly,"local",true,FolderStateChange.DropboxOnly)]
    [InlineData(FolderStateChange.PcOnly,"local remote",true,FolderStateChange.Synced)]
    [InlineData(FolderStateChange.DropboxOnly,"remote local remote",true,FolderStateChange.DropboxOnly)]
    public async Task A_click_beside_a_search_result_keeps_the_other_tick_and_is_stored(string stored,string clicks,bool open,string expected) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account"); var host=new ReleasedCommandHost([pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos",stored)]));
        host.Items("p").Add((new ItemInfo("Photos",Code:stored==FolderStateChange.PcOnly ? nameof(TextKey.InfoAppearedInDropbox) : nameof(TextKey.InfoAppearedOnPc)),false));
        (string,string)[] asked=[]; var dialogs=new RecordingDialogService {EditFolders=form=>{ asked=[..form.Rows.Select(row=>(row.Path,row.Outcome.Value))]; return true; }};
        var page=Page(new RecordingHost(host) {Listing=read=>read.Path==@"C:\" ? new(ApiResult.Ok,new FolderChild[]{new("Folder",true)}) : null},dialogs); await page.LoadExclusions();
        var rows=new Dictionary<string,FolderNode>();
        if(open) {
            var folder=page.Folders.LocalTree.Single(node=>node.Name==@"C:\"); await folder.Load.ExecuteAsync(); folder=Assert.Single(folder.Nodes)!; await folder.Load.ExecuteAsync();
            rows["local"]=folder.Nodes.Single(node=>node!.Name=="Photos")!;
        } else await page.Folders.RemoteTree[0].Load.ExecuteAsync();
        var browser=page.Folders.Browser!; browser.Search="Photos"; await browser.SubmitSearch.ExecuteAsync(); rows["remote"]=Assert.Single(browser.Roots);
        Assert.All(rows.Values,node=>Assert.False(node.Included));
        var ticks=rows.ToDictionary(row=>row.Key,row=>row.Value.Included);
        foreach(var side in clicks.Split(' ')) {
            await rows[side].Toggle.ExecuteAsync(); ticks[side]=ticks[side]!=true;
            Assert.Equal(ticks,rows.ToDictionary(row=>row.Key,row=>row.Value.Included));
        }
        await page.Save.ExecuteAsync(); Assert.False(page.HasError); Assert.Equal(("Photos",expected),Assert.Single(asked));
        Assert.Equal(expected==FolderStateChange.Synced ? [] : [expected],host.Pairs.Single().Definition.Rules.Exclusions.Select(FolderDraft.StoredState)); Assert.Empty(host.Items("p"));
    }

    /// <summary>Checks this case: a folder that came back below a folder ticked like it keeps its stored state in the rows of both previews.</summary>
    [Theory, InlineData("P/X","local",Kept.Local), InlineData("P/X","remote",Kept.Remote),
        InlineData("P/Q/X","local",Kept.Local), InlineData("P/Q/X","remote",Kept.Remote)]
    public async Task A_returned_child_matching_the_parent_survives_both_previews(string path,string side,Kept kept) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        var index=FolderDraft.Index([new(path,kept)]); var draft=new FolderDraft(); draft.Load(index.States,index.Below);
        var other=side=="local" ? "remote" : "local"; var state=index.States[path];
        Assert.Null(draft.Tick("P",side)); draft.Toggle(side,"P",false); draft.Toggle(side,"P",false);
        draft.Toggle(side,"P/Y",false); draft.Toggle(other,path,true); draft.Toggle(other,path,true);
        Assert.False(draft.Tick(path,side,true)); Assert.True(draft.Tick(path,other,true)); Assert.Null(draft.Tick("P",side));
        Task<FolderChild[]> List(string one,string address) {
            var parent=FolderSelection.Relative(one,one=="local" ? pair.LocalRoot : pair.RemoteRoot,address)!;
            return Task.FromResult<FolderChild[]>(parent=="P" && path=="P/Q/X" ? [new("Q",true),new("Y",true)] : [new("X",true,Appeared:true),new("Y",true)]);
        }
        var rows=await draft.Copy().Rows(pair,List);
        Assert.Contains(rows,row=>row.Key==path && row.Value==state);
        Assert.DoesNotContain(rows,row=>row.Key=="P/Y"); Assert.Equal(rows,await draft.Copy().Rows(pair,List));
    }

    /// <summary>Listing elsewhere does not turn one click into an untick or discard an answer matching the saved rule.</summary>
    [Theory, InlineData("refresh"), InlineData("create"), InlineData("rename"), InlineData("cancel"), InlineData("stale")]
    public async Task Replacing_listings_keeps_a_return_and_the_next_answer(string action) {
        var pair=LeftOut();
        var fixture=new ReleasedCommandHost([pair]); fixture.Items("p").Add((new ItemInfo("X",Code:nameof(TextKey.InfoAppearedOnPc)),false));
        var host=new FolderEdits(fixture); var dialogs=new RecordingDialogService(); var page=Page(host,dialogs); await page.LoadExclusions();
        var other=new FolderNode(page,pair.Definition,"local",@"C:\Other","Other",true);
        if(action=="rename") await page.Folders.PcBrowser!.NewFolder.ExecuteAsync(other);
        await page.Folders.Listing("local",pair.Definition.LocalRoot);
        var pc=new FolderNode(page,pair.Definition,"local",@"C:\Folder\X","X",true);
        var cloud=new FolderNode(page,pair.Definition,"remote","/Folder/X","X",true); Assert.False(pc.Included); Assert.False(cloud.Included);
        if(action=="refresh") await page.Folders.Browser!.Refresh.ExecuteAsync();
        else if(action=="cancel") {
            var undo=page.Folders.UndoFocusedTicks(); await PickTwo(page,"remote");
            var pending=new TaskCompletionSource<ApiResult>(); host.Hold=pending.Task;
            var edit=Click(page,"remote","Documents"); Assert.False(page.Editable); undo();
            pending.SetResult(new(ApiResult.Ok,Array.Empty<FolderChild>())); await edit; Assert.True(page.Editable);
        } else if(action=="stale") {
            int asked=0; dialogs.EditFolders=_=>++asked==1; host.Stale=true;
            await Click(page,"local","Y"); await page.Save.ExecuteAsync(); Assert.Equal(2,asked);
            await page.Discard.ExecuteAsync(); host.Stale=false; dialogs.EditFolders=null;
        } else {
            if(action=="create") await page.Folders.PcBrowser!.NewFolder.ExecuteAsync(other);
            var edit=Assert.Single(other.Nodes)!.Edit; Assert.NotNull(edit);
            if(action=="rename") { edit.Name="Named"; await edit.Commit.ExecuteAsync(); Assert.Equal("Named",Assert.Single(other.Nodes)!.Name); }
        }
        Assert.False(pc.Included); Assert.False(cloud.Included); await pc.Toggle.ExecuteAsync(); Assert.True(pc.Included); Assert.False(cloud.Included);
        await page.Save.ExecuteAsync(); Assert.False(page.HasError); var row=Assert.Single(host.Saved!.Rows);
        Assert.Equal(("X",FolderStateChange.DropboxOnly),(row.Path,row.State));
    }

    private sealed class FolderEdits(ReleasedCommandHost host) : ForwardingHost(host) {
        private string? created;
        public Task<ApiResult>? Hold;
        public bool Stale;
        public SetExclusion? Saved;
        public int Asked;
        public Queue<Task<ApiResult>> Replies=new();
        public FolderChild[] PairRows=[new("X",true,Appeared:true)];
        public override Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            if(input is CreateLocalFolder make) { created=make.Name; return Task.FromResult(new ApiResult(ApiResult.Ok,new CreatedLocalFolder(1,0,0,0))); }
            if(input is RenameLocalFolder rename) { created=rename.Name; return Task.FromResult(new ApiResult(ApiResult.Ok)); }
            if(input is SetExclusion {Preview:false} batch) {
                if(Stale) return Task.FromResult(new ApiResult(ApiResult.Stale));
                Saved=batch;
            }
            return Host.Call(method,input,ct);
        }
        public override Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) {
            if(input is not FolderChildren read || read.Account!=null) return Host.StreamAsync(method,input,output,ct);
            FolderChild[] rows=read.Pair!=null ? PairRows : created==null ? [] : [new(created,true)];
            if(read.Pair!=null) Asked++;
            return Replies.Count>0 ? Replies.Dequeue() : Hold??Task.FromResult(new ApiResult(ApiResult.Ok,rows));
        }
    }

    /// <summary>A cache hit is not a later observation.</summary>
    [Fact]
    public async Task Only_a_fresh_pair_listing_naming_the_folder_can_clear_its_return() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("X",Kept.Remote)]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok); var page=Page(host,new RecordingDialogService()); await page.LoadExclusions();
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:true)}));
        await page.Folders.Listing("local",pair.LocalRoot); var pc=new FolderNode(page,pair,"local",@"C:\Folder\X","X",true); Assert.False(pc.Included);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("X",true)}));
        await page.Folders.Listing("remote",pair.RemoteRoot); Assert.True(pc.Included);
        await page.Folders.Listing("local",pair.LocalRoot); Assert.True(pc.Included); Assert.Equal(2,host.Reads.Count);
    }

    /// <summary>A sibling carried through a split is not a choice to remove its other copy.</summary>
    [Fact]
    public async Task Splitting_a_saved_rule_does_not_answer_for_an_untouched_return() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("P"),new("P/X",Kept.Local)]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok); var page=Page(host,new RecordingDialogService()); await page.LoadExclusions();
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,host.Reads.Last().Path=="" ? new FolderChild[]{new("P",true)} : [new("X",true,Appeared:true),new("Y",true)]));
        var p=new FolderNode(page,pair,"local",@"C:\Folder\P","P",true); await p.OpenChildren(); Assert.False(p.Nodes.First()!.Included);
        await p.Nodes.Last()!.Toggle.ExecuteAsync(); await page.Save.ExecuteAsync(); Assert.False(page.HasError);
        Assert.Contains(host.Batches,b=>!b.Preview); Assert.All(host.Batches,b=>{
            Assert.Contains(b.Rows,r=>r.Path=="P/Y" && r.State==FolderStateChange.DropboxOnly);
            Assert.DoesNotContain(b.Rows,r=>r.Path=="P/X");
        });
    }

    /// <summary>Checks this case: one click on a folder asks only once whether it came back.</summary>
    [Fact]
    public async Task A_click_reads_the_return_once() {
        var (_,_,page)=SelectionPage(); await page.LoadExclusions(); int reads=0;
        await page.Folders.ExplorerToggle("local",@"C:\Folder\X",true,()=>{ reads++; return false; });
        Assert.Equal(1,reads); Assert.False(page.Tick(page.Selected!.Definition,"X","local"));
    }

    /// <summary>Checks this case: a search does not show that a folder came back; only the listing of the pair does, and one more click then answers for it.</summary>
    [Fact]
    public async Task Search_alone_knows_nothing_until_the_pair_lists_the_return() {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/","account")]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos",FolderStateChange.PcOnly)]));
        host.Items("p").Add((new ItemInfo("Photos",Code:nameof(TextKey.InfoAppearedInDropbox)),false));
        var record=new RecordingHost(host); var page=Page(record,new RecordingDialogService()); await page.LoadExclusions();
        var browser=page.Folders.Browser!; browser.Search="Photos"; await browser.SubmitSearch.ExecuteAsync(); var found=Assert.Single(browser.Roots);
        Assert.True(found.Included); await found.Toggle.ExecuteAsync(); Assert.False(found.Included); await found.Toggle.ExecuteAsync();
        Assert.True(found.Included); await page.Save.ExecuteAsync(); Assert.Empty(record.Sent.OfType<SetExclusion>());
        Assert.Empty(record.Streamed.OfType<FolderChildren>()); await page.Folders.RemoteTree[0].Load.ExecuteAsync(); Assert.False(found.Included);
        await found.Toggle.ExecuteAsync(); Assert.True(found.Included); await page.Save.ExecuteAsync(); Assert.Empty(host.Items("p"));
    }

    private sealed class NestedSearch(ReleasedCommandHost host) : ForwardingHost(host) {
        public override Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default)=>Host.Call(method,input,ct);
        public override async Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) {
            if(input is ItemSearch) {
                await output(FilesReadTests.Source.Frame(new("Photos",true),new("Photos2",true,Folder:"Photos")));
                return new(ApiResult.Ok,new FolderCursor("fixture"));
            }
            if(input is FolderChildren {Path:"Photos"}) return new(ApiResult.Ok,new FolderChild[]{new("Photos2",true,Appeared:true)});
            return await Host.StreamAsync(method,input,output,ct);
        }
    }

    /// <summary>Checks this case: a folder that came back shows unticked in the tree, below a found folder and as a hit of its own; each side takes its own click, and Save then syncs it.</summary>
    [Theory, InlineData(true,false), InlineData(false,false), InlineData(true,true)]
    public async Task A_folded_search_child_and_the_direct_hit_agree(bool fold,bool clear) {
        const string path="Photos/Photos2"; var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/","account")]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new(path,FolderStateChange.PcOnly)]));
        host.Items("p").Add((new ItemInfo(path,Code:nameof(TextKey.InfoAppearedInDropbox)),false));
        var page=Page(new NestedSearch(host),new RecordingDialogService {ConfirmResult=true}); await page.LoadExclusions();
        var pc=Top(page,"local"); await pc.OpenChildren(); var parent=pc.Nodes.Single(n=>n!.Name=="Photos")!; await parent.OpenChildren(); var local=Assert.Single(parent.Nodes)!;
        var browser=page.Folders.Browser!; browser.Search="Photos"; await browser.SubmitSearch.ExecuteAsync();
        var first=browser.Roots.First(); var direct=browser.Roots.Last(); Assert.Equal(path,direct.RelativePath);
        await first.OpenChildren(); var nested=Assert.Single(first.Nodes)!; if(fold) first.Expanded=false;
        if(clear) { browser.Search=""; var restored=browser.Roots.Single().Nodes.Single(n=>n!.Name=="Photos")!; await restored.OpenChildren(); direct=Assert.Single(restored.Nodes)!; }
        Assert.False(local.Included); Assert.False(nested.Included); Assert.False(direct.Included);
        await local.Toggle.ExecuteAsync(); Assert.True(local.Included); Assert.False(direct.Included);
        await direct.Toggle.ExecuteAsync(); Assert.True(local.Included); Assert.True(direct.Included);
        await page.Save.ExecuteAsync(); Assert.False(page.HasError); Assert.Empty(host.Pairs.Single().Definition.Rules.Exclusions); Assert.Empty(host.Items("p"));
    }

    /// <summary>Cancel with no edit in flight preserves both trees' Not synced marks.</summary>
    [Fact]
    public async Task Focused_Cancel_keeps_not_synced_marks_in_both_trees() {
        var (_,host,page)=SelectionPage(); await Click(page,"local","Photos"); await Click(page,"remote","Photos");
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("Photos",true)}));
        var local=Top(page,"local"); var remote=Top(page,"remote"); await local.Load.ExecuteAsync(); await remote.Load.ExecuteAsync();
        var pc=Assert.Single(local.Nodes)!; var dropbox=Assert.Single(remote.Nodes)!;
        Assert.True(pc.NotSynced); Assert.True(dropbox.NotSynced);
        var cancel=page.Folders.UndoFocusedTicks(); cancel();
        Assert.True(pc.NotSynced); Assert.True(dropbox.NotSynced);
    }

    /// <summary>Changing accounts after two picks still requires the new Dropbox folder before sending anything.</summary>
    [Fact]
    public async Task Save_after_two_picks_and_an_account_change_names_the_missing_folder() {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService()); await PickTwo(page,"local");
        page.Account="other"; var sends=host.Sends; await page.Save.ExecuteAsync();
        Assert.Equal(ClientText.Format(ClientKey.PairFolderMissing,ClientText.Get(ClientKey.Dropbox)),page.ErrorMessage);
        Assert.Equal(sends,host.Sends);
    }

    /// <summary>Sync again must survive the later Save even when other siblings stay unticked.</summary>
    [Fact]
    public async Task Sync_again_after_two_picks_is_in_the_confirmed_batch() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("Left",global::SyncShark.Core.Contracts.Kept.Local)]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok); var dialogs=new RecordingDialogService {ConfirmResult=false};
        var page=Page(host,dialogs); await PickTwo(page,"local");
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("Left",true),new("Other",true)}));
        await Assert.Single(page.ExcludedPaths).PrimaryCommand.ExecuteAsync(); Assert.Empty(host.Batches);
        await page.Save.ExecuteAsync(); var preview=Assert.Single(host.Batches); Assert.True(preview.Preview);
        Assert.Contains(preview.Rows,row=>row.Path=="Left" && row.State==FolderStateChange.Synced);
        Assert.Contains(preview.Rows,row=>row.Path=="Other" && row.State==FolderStateChange.PcOnly);
        dialogs.ConfirmResult=true; await page.Save.ExecuteAsync(); Assert.False(host.Batches.Last().Preview);
        Assert.Equal(preview.Rows.Select(row=>(row.Path,row.State)),host.Batches.Last().Rows.Select(row=>(row.Path,row.State)));
    }

    /// <summary>A late listing cannot undo Cancel or turn an edit into Save. Only a fresh click changes the second tick.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Unticking_the_second_folder_keeps_the_root_after_cancel_or_failure(bool cancel) {
        var (pair,host,page)=SelectionPage(); await PickTwo(page,"remote"); var undo=page.Folders.UndoFocusedTicks();
        var pending=new TaskCompletionSource<ApiResult>(); host.ChildReply=()=>pending.Task;
        var edit=Click(page,"remote","Documents"); Assert.False(page.Editable); Assert.False(await page.ResolveDraft());
        var save=page.Save.ExecuteAsync(); await Click(page,"remote","Photos");
        if(cancel) undo();
        pending.SetResult(cancel ? new(ApiResult.Ok,Array.Empty<FolderChild>()) : new(ApiResult.Failed,Reason:"Listing failed"));
        await Task.WhenAll(edit,save); Assert.True(page.Editable); Assert.Equal(!cancel,page.HasError);
        Assert.Empty(host.Batches); Assert.Same(pair,page.Editing); Assert.True(page.Folders.ProjectUnchanged);
        Assert.True(page.Folders.Selection.Tick("remote","/Folder/Documents"));
        Assert.True(page.Folders.Selection.Tick("remote","/Folder/Photos"));
        host.ChildReply=null; await Click(page,"remote","Documents"); Assert.Same(pair,page.Editing);
        Assert.True(page.Tick(pair,"Photos","remote")); Assert.False(page.Tick(pair,"Documents","remote")); Assert.Empty(host.Batches);
    }

    /// <summary>A refresh during Save invalidates the proposed rows without losing the original ticks.</summary>
    [Fact]
    public async Task A_replaced_listing_cannot_publish_a_pending_save() {
        var (_,host,page)=SelectionPage(); await PickTwo(page,"local");
        var pending=new TaskCompletionSource<ApiResult>(); host.ChildReply=()=>pending.Task;
        var saving=page.Save.ExecuteAsync(); Assert.False(page.Editable); page.Folders.NewListingSnapshot();
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Old",true)})); await saving;
        Assert.Empty(host.Batches); Assert.True(page.Folders.ProjectUnchanged); Assert.False(page.Edited);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("Current",true)}));
        await page.Save.ExecuteAsync(); Assert.Equal("Current",Assert.Single(host.Batches.Last().Rows).Path);
    }

    /// <summary>Beside another unsaved edit a click on the top row is refused as before, and the ticks below it stay.</summary>
    [Fact]
    public async Task A_click_on_the_top_row_beside_another_edit_keeps_the_ticks_below_it() {
        var page=Page(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]),new RecordingDialogService()); var top=Top(page,"local");
        await Click(page,"local","Photos"); page.Draft=IgnoreRule.Parse("FileName:pending"); await top.Toggle.ExecuteAsync();
        Assert.Equal(ClientText.Get(ClientKey.SaveOrDiscardFirst),page.ErrorMessage); Assert.Null(top.Included); Assert.False(page.Tick(page.Selected!.Definition,"Photos","local"));
    }

    /// <summary>Checks this case: a folder whose copy is still being removed has not come back: it keeps its stored ticks and is not sent by a click on the pair's top row.</summary>
    [Fact]
    public async Task A_folder_being_removed_keeps_its_stored_ticks_and_is_not_sent_from_the_top_row() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("X",Kept.Local),new("Z",Kept.Remote)],Removals=[new global::SyncShark.Core.Contracts.PendingRemoval("X",global::SyncShark.Core.Contracts.Side.Remote,"root")]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok) {ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:true),new("Z",true)}))};
        var page=Page(host,new RecordingDialogService()); await page.LoadExclusions();
        var pc=Top(page,"local"); var cloud=Top(page,"remote"); await pc.Load.ExecuteAsync(); await cloud.Load.ExecuteAsync();
        var pcX=pc.Nodes.OfType<FolderNode>().Single(n=>n.Name=="X"); var cloudX=cloud.Nodes.OfType<FolderNode>().Single(n=>n.Name=="X");
        Assert.False(pcX.Included); Assert.True(cloudX.Included);
        await cloud.Toggle.ExecuteAsync();
        await page.Save.ExecuteAsync();
        Assert.DoesNotContain(host.Batches.SelectMany(batch=>batch.Rows),row=>row.Path=="X");
        Assert.Contains(host.Batches.SelectMany(batch=>batch.Rows),row=>row.Path=="Z" && row.State==FolderStateChange.Synced);
    }

    /// <summary>Checks this case: a folder being removed inside a folder above it is not noted, and clicking that folder twice does not send it.</summary>
    [Fact]
    public async Task A_folder_being_removed_inside_a_clicked_folder_keeps_its_ticks_and_is_not_sent() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("P/X",Kept.Local)],Removals=[new global::SyncShark.Core.Contracts.PendingRemoval("P/X",global::SyncShark.Core.Contracts.Side.Remote,"root")]}};
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok) {ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:true),new("Y",true)}))};
        var page=Page(host,new RecordingDialogService()); await page.LoadExclusions();
        var pcP=new FolderNode(page,page.Selected!.Definition,"local",@"C:\Folder\P","P",true); await pcP.OpenChildren();
        var cloudP=new FolderNode(page,page.Selected!.Definition,"remote","/Folder/P","P",true); await cloudP.OpenChildren();
        var pcX=pcP.Nodes.OfType<FolderNode>().Single(n=>n.Name=="X"); var cloudX=cloudP.Nodes.OfType<FolderNode>().Single(n=>n.Name=="X");
        Assert.False(pcX.Included); Assert.True(cloudX.Included);
        await pcP.Toggle.ExecuteAsync(); await pcP.Toggle.ExecuteAsync();
        await page.Save.ExecuteAsync();
        Assert.DoesNotContain(host.Batches.SelectMany(batch=>batch.Rows),row=>row.Path=="P/X");
        Assert.Contains(host.Batches.SelectMany(batch=>batch.Rows),row=>row.Path=="P" && row.State==FolderStateChange.PcOnly);
    }

    // The editor of the first pair of this host with its saved choices, and the host as the editor reaches it.
    private static async Task<(FolderEdits Host,PairsViewModel Page)> Editor(ReleasedCommandHost released) {
        var host=new FolderEdits(released); var page=Page(host,new RecordingDialogService()); await page.LoadExclusions();
        return (host,page);
    }

    // A pair whose folder X is kept in Dropbox only.
    private static PairInfo LeftOut() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        return pair with {Definition=pair.Definition with {Rules=pair.Definition.Rules with {Exclusions=[new("X",Kept.Remote)]}}};
    }

    // Its editor after the PC's list has named folder X as one that came back.
    private static async Task<(FakeHostState State,FolderEdits Host,PairsViewModel Page)> ReturnedFolder(PairInfo pair) {
        var state=new FakeHostState(); var fixture=new ReleasedCommandHost([pair],state);
        fixture.Items("p").Add((new ItemInfo("X",Code:nameof(TextKey.InfoAppearedOnPc)),false));
        var (host,page)=await Editor(fixture);
        await page.Folders.Listing("local",pair.Definition.LocalRoot);
        return (state,host,page);
    }

    /// <summary>Checks this case: a returned answer survives a refresh of the same pair in newly decoded lists, so one click still sends it.</summary>
    [Fact]
    public async Task A_returned_answer_survives_a_refresh_in_newly_decoded_lists() {
        var (state,host,page)=await ReturnedFolder(LeftOut());
        var pcX=new FolderNode(page,page.Selected!.Definition,"local",@"C:\Folder\X","X",true);
        var cloudX=new FolderNode(page,page.Selected!.Definition,"remote","/Folder/X","X",true);
        Assert.False(pcX.Included); Assert.False(cloudX.Included);
        var before=state.Pairs["p"];
        state.Pairs["p"]=before with {Definition=before.Definition with {Rules=before.Definition.Rules with {Paused=true,Exclusions=[..before.Definition.Rules.Exclusions],Removals=[..before.Definition.Rules.Removals]}}};
        page.Refresh(); await page.LoadExclusions();
        Assert.False(pcX.Included); Assert.False(cloudX.Included);
        await pcX.Toggle.ExecuteAsync();
        await page.Save.ExecuteAsync();
        var row=Assert.Single(host.Saved!.Rows); Assert.Equal(("X",FolderStateChange.DropboxOnly),(row.Path,row.State));
    }

    /// <summary>Checks this case: another Dropbox folder of the same pair begins returned answers anew, even when its rules are equal.</summary>
    [Fact]
    public async Task Another_dropbox_folder_of_the_pair_begins_returned_answers_anew() {
        var (state,_,page)=await ReturnedFolder(LeftOut());
        Assert.True(page.Appeared("X"));
        var before=state.Pairs["p"];
        state.Pairs["p"]=before with {Definition=before.Definition with {RemoteRoot="/Other",Rules=before.Definition.Rules with {Exclusions=[..before.Definition.Rules.Exclusions],Removals=[..before.Definition.Rules.Removals]}}};
        page.Refresh(); await page.LoadExclusions();
        Assert.False(page.Appeared("X"));
        Assert.True(new FolderNode(page,page.Selected!.Definition,"local",@"C:\Folder\X","X",true).Included);
        Assert.False(new FolderNode(page,page.Selected!.Definition,"remote","/Other/X","X",true).Included);
    }

    /// <summary>Checks this case: another PC folder identity at the same path begins returned answers anew, and a listing asked for before it cannot write into the new notes.</summary>
    [Fact]
    public async Task Another_pc_folder_identity_at_the_same_path_begins_returned_answers_anew() {
        var pair=LeftOut();
        pair=pair with {Definition=pair.Definition with {Roots=new global::SyncShark.Core.Contracts.RootIds(1,"before","id:p","ns")}};
        var (state,host,page)=await ReturnedFolder(pair);
        Assert.True(page.Appeared("X"));
        var pending=new TaskCompletionSource<ApiResult>(); host.Hold=pending.Task;
        page.Folders.NewListingSnapshot();
        var earlier=page.Folders.Listing("local",pair.Definition.LocalRoot);
        var before=state.Pairs["p"];
        state.Pairs["p"]=before with {Definition=before.Definition with {Roots=new global::SyncShark.Core.Contracts.RootIds(1,"after","id:p","ns"),Rules=before.Definition.Rules with {Exclusions=[..before.Definition.Rules.Exclusions],Removals=[..before.Definition.Rules.Removals]}}};
        page.Refresh(); await page.LoadExclusions();
        Assert.False(page.Appeared("X"));
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:true)})); await earlier;
        Assert.False(page.Appeared("X"));
    }

    /// <summary>Checks this case: a branch never opened before is opened, its answer is held, Refresh is pressed for the same folder: the held answer asks again and the branch shows the new rows, not empty and not busy.</summary>
    [Fact]
    public async Task Refresh_pressed_while_a_never_opened_branch_is_listing_is_answered() {
        var (host,page)=await Editor(new([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]));
        host.PairRows=[new("Old",true)];
        var pending=new TaskCompletionSource<ApiResult>(); host.Hold=pending.Task;
        var branch=Top(page,"remote"); Assert.Null(Assert.Single(branch.Nodes));
        var opening=branch.OpenChildren(); Assert.True(branch.Loading); Assert.Null(Assert.Single(branch.Nodes));
        await page.Folders.Browser!.Refresh.ExecuteAsync(branch);
        host.PairRows=[new("Fresh",true)]; host.Hold=null;
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Old",true)})); await opening;
        Assert.False(branch.Loading); Assert.Equal("Fresh",Assert.Single(branch.Nodes)?.Name);
    }

    /// <summary>Checks this case: a branch whose rows stand already lists again, and Refresh pressed during that listing is answered with the new rows while the old answer never shows.</summary>
    [Fact]
    public async Task Refresh_pressed_while_an_open_branch_is_listing_is_answered() {
        var (host,page)=await Editor(new([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]));
        host.PairRows=[new("Standing",true)];
        var branch=Top(page,"remote"); await branch.OpenChildren();
        Assert.Equal("Standing",Assert.Single(branch.Nodes)!.Name);
        host.PairRows=[new("Old",true)];
        var pending=new TaskCompletionSource<ApiResult>(); host.Hold=pending.Task;
        page.Folders.NewListingSnapshot();
        var loading=branch.OpenChildren(); Assert.True(branch.Loading);
        await page.Folders.Browser!.Refresh.ExecuteAsync(branch);
        host.PairRows=[new("Fresh",true)]; host.Hold=null;
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Old",true)})); await loading;
        Assert.False(branch.Loading); Assert.Equal("Fresh",Assert.Single(branch.Nodes)?.Name);
    }

    /// <summary>Checks this case: a branch asked before the pair's folder was replaced at the same path never shows the old rows: the held answer asks again and the new rows show without opening the branch again.</summary>
    [Fact]
    public async Task A_branch_asked_before_the_pair_folder_is_replaced_shows_the_new_rows_without_opening_it_again() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        pair=pair with {Definition=pair.Definition with {Roots=new global::SyncShark.Core.Contracts.RootIds(1,"before","id:p","ns")}};
        var state=new FakeHostState(); var fixture=new ReleasedCommandHost([pair],state);
        var (host,page)=await Editor(fixture);
        host.PairRows=[new("Old",true)];
        var pending=new TaskCompletionSource<ApiResult>(); host.Hold=pending.Task;
        var branch=Top(page,"local"); var opening=branch.OpenChildren(); Assert.True(branch.Load.IsExecuting);
        var before=state.Pairs["p"];
        state.Pairs["p"]=before with {Definition=before.Definition with {Roots=new global::SyncShark.Core.Contracts.RootIds(1,"after","id:p","ns"),Rules=before.Definition.Rules with {Exclusions=[..before.Definition.Rules.Exclusions],Removals=[..before.Definition.Rules.Removals]}}};
        page.Refresh(); await page.LoadExclusions();
        Assert.Null(Assert.Single(branch.Nodes));
        host.Hold=null; host.PairRows=[new("New",true)];
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Old",true)})); await opening;
        Assert.False(branch.Load.IsExecuting);
        Assert.Equal("New",Assert.Single(branch.Nodes)?.Name);
    }

    /// <summary>Checks this case: when the tree changes to another pair while a listing is held, the old answer is neither shown nor asked again.</summary>
    [Fact]
    public async Task A_held_answer_after_the_tree_changes_to_another_pair_asks_no_second_question() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        var host=new FolderEdits(new ReleasedCommandHost([pair,TestHost.Pair("o","Pair B",@"C:\Other","/Other","account")]));
        var page=Page(host,new RecordingDialogService()); page.SelectPair("p"); await page.LoadExclusions();
        host.PairRows=[new("Old",true)];
        var pending=new TaskCompletionSource<ApiResult>(); host.Hold=pending.Task;
        var branch=Top(page,"remote");
        var opening=branch.OpenChildren(); Assert.True(branch.Loading); Assert.Equal(1,host.Asked);
        await page.Folders.Browser!.Refresh.ExecuteAsync(branch);
        page.SelectPair("o"); Assert.Equal("o",page.Selected!.Definition.Id);
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Old",true)})); await opening;
        Assert.False(branch.Loading); Assert.Equal(1,host.Asked); Assert.Null(Assert.Single(branch.Nodes));
    }

    // The first question of Dropbox's top row, asked and not answered yet.
    private async Task<(FolderEdits Host,PairsViewModel Page,TaskCompletionSource<ApiResult> Held,FolderNode Branch,Task Opening)> FirstQuestionHeld() {
        var (host,page)=await Editor(new([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]));
        var held=new TaskCompletionSource<ApiResult>(); host.Replies.Enqueue(held.Task);
        var branch=Top(page,"remote");
        return (host,page,held,branch,branch.Load.ExecuteAsync(this));
    }

    /// <summary>Checks this case: a first question held and failed after Refresh is not told: the row asks again against the new listings and shows their rows.</summary>
    [Fact]
    public Task A_failed_held_answer_after_Refresh_shows_the_new_question_rows() =>
        NewQuestionRowsAfterRefresh(held=>held.SetResult(new(ApiResult.Failed,Reason:"Listing failed")));

    // The held first question ends this way after Refresh; the row then shows what its new question lists.
    private async Task NewQuestionRowsAfterRefresh(Action<TaskCompletionSource<ApiResult>> end) {
        var (host,page,held,branch,opening)=await FirstQuestionHeld();
        Assert.True(branch.Loading); Assert.Null(Assert.Single(branch.Nodes)); Assert.Equal(1,host.Asked);
        await page.Folders.Browser!.Refresh.ExecuteAsync(branch);
        host.PairRows=[new("Fresh",true)];
        end(held); await opening;
        Assert.False(branch.Loading); Assert.False(branch.HasError); Assert.False(page.HasError);
        Assert.Equal("Fresh",Assert.Single(branch.Nodes)?.Name);
    }

    /// <summary>Checks this case: a first question held and cancelled after Refresh is not told: the row asks again against the new listings and shows their rows.</summary>
    [Fact]
    public Task A_cancelled_held_answer_after_Refresh_shows_the_new_question_rows() =>
        NewQuestionRowsAfterRefresh(held=>held.SetException(new OperationCanceledException()));

    /// <summary>Checks this case: rows are shown and the other side's question held; Refresh is pressed: the row lists anew, shows the new rows, and the old rows never come back after them.</summary>
    [Fact]
    public async Task Refresh_pressed_while_the_other_side_is_asked_shows_the_new_rows_and_never_returns_to_old() {
        var (host,page)=await Editor(new([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]));
        var other=new TaskCompletionSource<ApiResult>();
        host.Replies.Enqueue(Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("Old",true)})));
        host.Replies.Enqueue(other.Task);
        var branch=Top(page,"remote"); var seen=new List<string?>();
        branch.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(FolderNode.Nodes)) seen.Add(string.Join(",",branch.Nodes.OfType<FolderNode>().Select(n=>n.Name))); };
        var opening=branch.OpenChildren();
        Assert.True(branch.Loading); Assert.Equal("Old",Assert.Single(branch.Nodes)?.Name); Assert.Equal(2,host.Asked);
        await page.Folders.Browser!.Refresh.ExecuteAsync(branch);
        host.PairRows=[new("Fresh",true)];
        other.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Old",true)})); await opening;
        Assert.False(branch.Loading); Assert.False(branch.HasError); Assert.False(page.HasError);
        Assert.Equal("Fresh",Assert.Single(branch.Nodes)?.Name);
        Assert.Equal(["Old","Fresh"],seen);
    }

    /// <summary>Checks this case: without Refresh a held failure is told as today, and Retry lists again.</summary>
    [Fact]
    public async Task A_failure_without_Refresh_is_told_and_Retry_lists_again() {
        var (host,_,held,branch,opening)=await FirstQuestionHeld();
        Assert.True(branch.Loading); Assert.Equal(1,host.Asked);
        held.SetResult(new(ApiResult.Failed,Reason:"Listing failed")); await opening;
        Assert.False(branch.Loading); Assert.True(branch.HasError); Assert.Null(Assert.Single(branch.Nodes));
        host.PairRows=[new("Fresh",true)];
        await branch.Load.ExecuteAsync();
        Assert.False(branch.HasError); Assert.Equal("Fresh",Assert.Single(branch.Nodes)?.Name);
    }

    /// <summary>Checks this case: when the newest question fails after Refresh, the failure is told as today.</summary>
    [Fact]
    public async Task A_failure_of_the_newest_question_after_Refresh_is_told() {
        var (host,page,held,branch,opening)=await FirstQuestionHeld();
        Assert.True(branch.Loading); Assert.Equal(1,host.Asked);
        await page.Folders.Browser!.Refresh.ExecuteAsync(branch);
        host.Replies.Enqueue(Task.FromResult(new ApiResult(ApiResult.Failed,Reason:"Listing failed")));
        held.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Old",true)})); await opening;
        Assert.False(branch.Loading); Assert.True(branch.HasError); Assert.Null(Assert.Single(branch.Nodes));
    }

    /// <summary>Checks this case: when the tree changes to another pair while the other side is asked, the released answer asks nothing more.</summary>
    [Fact]
    public async Task A_tree_change_while_the_other_side_is_asked_asks_no_further_question() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        var host=new FolderEdits(new ReleasedCommandHost([pair,TestHost.Pair("o","Pair B",@"C:\Other","/Other","account")]));
        var page=Page(host,new RecordingDialogService()); page.SelectPair("p"); await page.LoadExclusions();
        var other=new TaskCompletionSource<ApiResult>();
        host.Replies.Enqueue(Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("Standing",true)})));
        host.Replies.Enqueue(other.Task);
        var branch=Top(page,"remote");
        var opening=branch.OpenChildren();
        Assert.True(branch.Loading); Assert.Equal("Standing",Assert.Single(branch.Nodes)?.Name); Assert.Equal(2,host.Asked);
        page.SelectPair("o"); await page.LoadExclusions();
        Assert.Equal("o",page.Selected!.Definition.Id);
        other.SetResult(new(ApiResult.Ok,new FolderChild[]{new("Other",true)})); await opening;
        Assert.False(branch.Loading); Assert.Equal(2,host.Asked); Assert.Equal("Standing",Assert.Single(branch.Nodes)?.Name);
    }

    /// <summary>A listing of the other side held while Refresh was pressed cannot undo the newer listing's answer when it arrives late.</summary>
    [Fact]
    public Task A_late_listing_naming_a_returned_folder_cannot_undo_a_newer_listing_that_named_it_not_returned() => LateListing(returned:false);

    // The newer listing names folder X returned or not, and the held one says the opposite when it arrives.
    private static async Task LateListing(bool returned) {
        var (host,page)=await Editor(new([LeftOut()]));
        var other=new TaskCompletionSource<ApiResult>();
        host.Replies.Enqueue(Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("X",true)})));
        host.Replies.Enqueue(other.Task);
        var branch=Top(page,"remote"); var opening=branch.OpenChildren();
        Assert.True(branch.Loading); Assert.Equal("X",Assert.Single(branch.Nodes)?.Name); Assert.Equal(2,host.Asked);
        host.PairRows=[new("X",true,Appeared:returned)];
        await page.Folders.Browser!.Refresh.ExecuteAsync(Top(page,"remote"));
        other.SetResult(new(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:!returned)})); await opening;
        var remoteX=Assert.Single(branch.Nodes)!; var pcX=new FolderNode(page,page.Selected!.Definition,"local",@"C:\Folder\X","X",true);
        Assert.Equal(!returned,pcX.Included); Assert.False(remoteX.Included);
        page.NotifyTicks();
        Assert.Equal(!returned,pcX.Included); Assert.False(remoteX.Included);
    }

    /// <summary>The same, with the roles changed: the held answer names the folder not returned and the newer listing names it returned.</summary>
    [Fact]
    public Task A_late_listing_that_named_a_folder_not_returned_cannot_undo_a_newer_listing_that_named_it_returned() => LateListing(returned:true);

    /// <summary>A note taken before Refresh stays when the new listing does not name the folder.</summary>
    [Fact]
    public async Task A_note_taken_before_Refresh_stays_when_the_new_listing_does_not_name_the_folder() {
        var pair=LeftOut(); var (host,page)=await Editor(new([pair]));
        host.PairRows=[new("X",true,Appeared:true)];
        await page.Folders.Listing("local",pair.Definition.LocalRoot);
        var other=new TaskCompletionSource<ApiResult>();
        host.Replies.Enqueue(other.Task);
        var held=page.Folders.Listing("remote",pair.Definition.RemoteRoot);
        host.PairRows=[new("Y",true)];
        await page.Folders.Browser!.Refresh.ExecuteAsync(Top(page,"remote"));
        other.SetResult(new(ApiResult.Ok,new FolderChild[]{new("X",true,Appeared:true)})); await held;
        var pcX=new FolderNode(page,page.Selected!.Definition,"local",@"C:\Folder\X","X",true);
        var remoteX=new FolderNode(page,page.Selected!.Definition,"remote","/Folder/X","X",true);
        Assert.False(pcX.Included); Assert.False(remoteX.Included);
        page.NotifyTicks();
        Assert.False(pcX.Included); Assert.False(remoteX.Included);
    }
}
