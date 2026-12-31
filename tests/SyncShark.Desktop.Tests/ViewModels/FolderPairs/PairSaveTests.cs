using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>What one Save asks, and what the page says when a Save, a folder choice or a folder read cannot go on.</summary>
public sealed class PairSaveTests
{
    // A new pair whose Dropbox folder is the account root with one folder unticked, so its Save has something to list.
    private static async Task<(RecordingHost,RecordingDialogService,PairsViewModel)> NewPairWithAnUntickedFolder() {
        var host=new RecordingHost(new ReleasedCommandHost([])); var dialogs=new RecordingDialogService {FolderToPick=AppContext.BaseDirectory}; var page=Page(host,dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        var root=page.Folders.RemoteTree.Single(); await root.Toggle.ExecuteAsync(); await root.Load.ExecuteAsync();
        await root.Nodes.First(n=>n is {IsFile:false})!.Toggle.ExecuteAsync();
        return (host,dialogs,page);
    }

    /// <summary>One box asks for the new pair, its choices and its folders, and it never promises that nothing is removed.</summary>
    [Fact]
    public async Task Creating_a_partly_ticked_pair_asks_once_and_sends_the_choices_made_in_that_box() {
        var (host,dialogs,page)=await NewPairWithAnUntickedFolder(); FolderSave? box=null; var folder=FakeStrings.Get("SampleDocumentsFolder");
        dialogs.EditFolders=form=>{
            Assert.Null(box); box=form; Assert.True(form.Ready); Assert.Equal((folder,FolderStateChange.DropboxOnly),form.Rows.Select(r=>(r.Path,r.Outcome.Value)).Single()); Assert.Same(page.EditorChoices,form.Choices);
            form.Choices!.Differs=form.Choices.DiffersOptions.Single(o=>o.Rule==global::SyncShark.Core.Contracts.FirstRunPolicy.DropboxWins);
            form.Choices.OneSide=form.Choices.OneSideOptions.Single(o=>o.Value==FolderStateChange.Match);
            return true;
        };
        await page.Save.ExecuteAsync();
        Assert.Empty(dialogs.Confirmations); Assert.Equal(ClientText.Get(ClientKey.AddPair),box!.Title);
        Assert.DoesNotContain("No files will be removed",box.Endpoints,StringComparison.OrdinalIgnoreCase);
        var add=Assert.Single(host.Sent.OfType<AddPair>(),a=>!a.Preview); var row=Assert.Single(add.Rows!);
        Assert.Equal((folder,FolderStateChange.DropboxOnly),(row.Path,row.State)); Assert.Equal(("dropbox",FolderStateChange.Match),(add.FirstSync,add.OneSide));
        var kept=Assert.Single(Assert.Single(host.Pairs).Definition.Rules.Exclusions); Assert.Equal((folder,global::SyncShark.Core.Contracts.Kept.Remote),(kept.Path,kept.Kept));
    }

    /// <summary>Ticks that change nothing ask nothing: the rest of the Save goes on, and the trees show what the folders have.</summary>
    [Fact]
    public async Task A_Save_whose_ticks_change_no_folder_asks_nothing_and_goes_on() {
        var host=new RecordingHost(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")])); var dialogs=new RecordingDialogService {EditFolders=_=>{ Assert.Fail("An empty question"); return false; }};
        var page=Page(host,dialogs); page.SelectPair("p"); var root=page.Folders.RemoteTree.Single(); int told=0,listed=0;
        // F holds B on both sides and a folder that only the PC has, which the tick on the Dropbox side cannot take away.
        host.Listing=read=>{ listed=told; return new(ApiResult.Ok,read.Side==global::SyncShark.Cli.Shared.OptionKeys.LocalValue ? new FolderChild[]{new("B",true),new("pc",true)} : [new("B",true)]); };
        root.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(root.Included)) told++; };
        await Click(page,SetExclusion.Remote,"F"); await Click(page,SetExclusion.Remote,"F/B"); Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileName, "c")); Assert.True(page.Edited);
        await page.Save.ExecuteAsync();
        Assert.False(page.HasError); Assert.DoesNotContain(host.Sent,sent=>sent is SetExclusion); Assert.NotEmpty(Assert.Single(host.Pairs).Definition.Rules.Ignores);
        Assert.False(page.Edited); Assert.True(told>listed); Assert.True(page.Tick(page.Selected!.Definition,"F",SetExclusion.Remote));
    }

    /// <summary>A cancelled box lets go of the editor's choices: changing them later sends nothing.</summary>
    [Fact]
    public async Task Choices_changed_after_a_cancelled_box_send_no_preview() {
        var (host,dialogs,page)=await NewPairWithAnUntickedFolder(); dialogs.EditFolders=_=>false;
        await page.Save.ExecuteAsync(); var sent=host.Sent.Count; Assert.NotEqual(0,sent);
        page.EditorChoices.Differs=page.EditorChoices.DiffersOptions.Last();
        Assert.Equal(sent,host.Sent.Count); Assert.Empty(host.Pairs);
    }

    /// <summary>Leaving the editor with Save while Dropbox cannot be read shows why and keeps the new pair open.</summary>
    [Fact]
    public async Task A_Save_that_fails_while_leaving_the_editor_says_why_and_keeps_the_draft() {
        var (host,dialogs,page)=await NewPairWithAnUntickedFolder(); page.Folders.NewListingSnapshot();
        host.Listing=_=>new(ApiResult.Unavailable); dialogs.DraftAnswer=DraftChoice.Save; var draft=page.Selected;
        Assert.False(await page.SelectAsync(null));
        Assert.True(page.HasError); Assert.Same(draft,page.Selected); Assert.True(page.Editable); Assert.Empty(host.Pairs);
    }

    /// <summary>A folder cannot be chosen beside other unsaved edits; the page says so until they are discarded.</summary>
    [Fact]
    public async Task Choosing_a_folder_beside_other_edits_says_why_it_is_refused() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account"); var reason=ClientText.Get(ClientKey.SaveOrDiscardFirst);
        var page=Page(new ReleasedCommandHost([pair]),new RecordingDialogService {FolderToPick=@"C:\Other"});
        page.Draft=IgnoreRule.Parse("FileName:pending"); await page.BrowseLocal.ExecuteAsync(); Assert.Equal(reason,page.ErrorMessage);
        await page.Discard.ExecuteAsync(); Assert.False(page.HasError);
        page.Draft=IgnoreRule.Parse("FileName:pending"); await page.Folders.ExplorerToggle(SetExclusion.Remote,"/Other",false,()=>false); Assert.Equal(reason,page.ErrorMessage);
        Assert.Equal(pair.Definition,page.Selected!.Definition); Assert.True(page.EditsAllowed);
    }

    /// <summary>A PC folder lists and takes a new folder while Dropbox cannot be read; the log says why the other side is missing.</summary>
    [Fact]
    public async Task An_unreadable_Dropbox_side_leaves_the_PC_side_usable() {
        using var log=new FailureLog();
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition; var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Unavailable);
        var page=Page(host,new RecordingDialogService()); var browser=page.Folders.PcBrowser!; var folder=new FolderNode(page,pair,"local",pair.LocalRoot,"Folder",true);
        await folder.OpenChildren(); Assert.False(folder.HasError); Assert.NotEmpty(folder.Nodes);
        host.Reads.Clear(); await browser.NewFolder.ExecuteAsync(folder);
        Assert.Null(browser.ErrorMessage); Assert.False(folder.HasError); Assert.Equal(1,host.CreateCount);
        Assert.NotNull(Assert.Single(folder.Nodes,n=>n!.Name==host.Created)!.Edit);
        Assert.Contains(host.Reads,read=>read.Side==SetExclusion.Remote);
        Assert.Contains(log.Lines(),line=>line.Contains(HostOutcomeText.Display(new(ApiResult.Unavailable))));
    }

    /// <summary>Typing asks Dropbox nothing; Enter asks once.</summary>
    [Fact]
    public async Task The_Dropbox_folder_search_asks_once_on_Enter() {
        var host=new RecordingHost(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/","account")])); var page=Page(host,new RecordingDialogService());
        var browser=page.Folders.Browser!; const string typed="Documents";
        for(int letters=1;letters<=typed.Length;letters++) browser.Search=typed[..letters];
        Assert.Empty(host.Streamed.OfType<ItemSearch>()); await browser.SubmitSearch.ExecuteAsync();
        Assert.Equal(typed,Assert.Single(host.Streamed.OfType<ItemSearch>()).Query); Assert.Equal(typed,Assert.Single(browser.Roots).Name);
    }
}
