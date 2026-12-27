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
        vm.RuleInput="FileName:test"; await vm.AddRule.ExecuteAsync(); await Assert.Single(vm.IgnoreRows.SkipLast(1)).PrimaryCommand.ExecuteAsync(); Assert.Empty(vm.IgnoreRows.SkipLast(1)); Assert.Empty(host.Updates);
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
        FolderNode Node(string parent,string path,string label,bool isFolder) => new(page,pair,side,FolderSelection.Child(side,parent,path),label,isFolder,appeared:true);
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

    /// <summary>Two folders ticked in an unticked pair make its folder the synced one again, with the rest unticked. Until that is saved, no file can be ticked and no exclusion changed, and both show it.</summary>
    [Fact]
    public async Task Ticks_that_chose_the_pairs_folder_again_are_saved_before_other_edits() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition; var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok);
        var page=Page(host,new RecordingDialogService()); page.SelectPair(pair.Id);
        // The file's row is one that the page's own tree has listed: the page tells it of every change.
        async Task<FolderNode> Listed(FolderNode parent,FolderChild row) { host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new[]{row})); await parent.Load.ExecuteAsync(); return Assert.Single(parent.Nodes)!; }
        var folder=await Listed(page.Folders.LocalTree.Single(n=>n.Name==@"C:\"),new("Folder",true));
        var file=await Listed(folder,new("a.txt",false)); Assert.True(file.Toggle.CanExecute(null));
        bool? offered=null; file.Toggle.CanExecuteChanged+=(_,_)=>offered=file.Toggle.CanExecute(null);
        bool? bound=null; page.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(page.EditsAllowed)) bound=page.EditsAllowed; };
        await Top(page,"local").Toggle.ExecuteAsync(); await Click(page,"local","Photos"); await Click(page,"local","Documents");
        Assert.Same(pair,page.Editing); Assert.True(page.Folders.ProjectUnchanged); Assert.Null(Top(page,"local").Included); Assert.False(file.Included);
        Assert.False(offered); Assert.False(bound);
        await Top(page,"local").Toggle.ExecuteAsync();
        Assert.True(offered); Assert.True(bound); Assert.True(file.Included); Assert.False(page.Edited);
    }

    /// <summary>Beside another unsaved edit a click on the top row is refused as before, and the ticks below it stay.</summary>
    [Fact]
    public async Task A_click_on_the_top_row_beside_another_edit_keeps_the_ticks_below_it() {
        var page=Page(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]),new RecordingDialogService()); var top=Top(page,"local");
        await Click(page,"local","Photos"); page.Draft="FileName:pending"; await top.Toggle.ExecuteAsync();
        Assert.Equal(ClientText.Get(ClientKey.SaveOrDiscardFirst),page.ErrorMessage); Assert.Null(top.Included); Assert.False(page.Tick(page.Selected!.Definition,"Photos","local"));
    }
}
