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
    public async Task Pc_only_save_failure_shows_the_requirement_and_host_reason_and_keeps_the_draft(string status)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        const string reason="Could not read Photos/example.txt on this PC. Access denied.";
        var host=new SelectionHost(pair,"ok","ok") {SaveReply=new(status,Reason:reason)};
        var editor=Page(host,new RecordingDialogService());
        await Click(editor,"local","Photos"); await editor.Save.ExecuteAsync();
        Assert.Contains("all its files must be available on this PC",editor.ErrorMessage); Assert.Contains(reason,editor.ErrorMessage);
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
        vm.RuleInput="FileName:test"; await vm.AddRule.ExecuteAsync(); await Assert.Single(vm.IgnoreRows).PrimaryCommand.ExecuteAsync(); Assert.Empty(vm.IgnoreRows); Assert.Empty(host.Updates);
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
        foreach(var path in new[]{@"C:\Folder",@"D:\Folder"}) await page.Folders.ExplorerToggle("local",path,false,false,()=>false);
        Assert.NotEqual(before,page.ErrorMessage); cancel(); Assert.Equal(before,page.ErrorMessage);
    }
}
