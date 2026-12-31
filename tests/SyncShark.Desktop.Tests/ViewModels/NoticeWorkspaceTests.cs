using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Notices on the released host: actions, their errors and the rows they leave.</summary>
public class NoticeWorkspaceTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Documents", @"C:\sample", "/sample", "account");
    private readonly RecordingDialogService dialogs = new();

    /// <summary>Cancel after the preview sends no change.</summary>
    [Fact]
    public void Cancelling_notice_confirmation_only_previews_and_never_changes_rules()
    {
        var host = new ReleasedCommandHost(new[] {pair}); host.Items(pair.Definition.Id).Add(TestHost.Notice("visible","doc/a",null));
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions()); vm.ShowVisible(pair); vm.Detail=vm.ToRow(pair,host.Items(pair.Definition.Id)[0].Item,false); dialogs.ConfirmResult=false; var before=host.Sends; vm.Exclude.Execute(null);
        Assert.Equal(before+1,host.Sends); Assert.Null(vm.ErrorMessage); Assert.Empty(host.Pairs.Single().Definition.Rules.Exclusions);
    }

    /// <summary>Reset on the notice of a stopped Google Drive pair does not offer Respect Deletes, which the host would not keep.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Reset_offers_respect_deletes_only_with_Dropbox(bool drive)
    {
        var owner = Views.PairsPageTests.ServicePair(drive);
        var vm = new NoticesViewModel(new ReleasedCommandHost([owner]), dialogs, new RecordingExternalActions());
        dialogs.ConfirmResult = false;
        await vm.ResetRoots.ExecuteAsync(new NoticeTarget("a", "Pair A", new(null, nameof(global::SyncShark.Core.Contracts.TextKey.FailRootChanged)), false));
        var offered = Assert.Single(dialogs.Confirmations).Choices!.OneSideOptions.Select(option => option.Value);
        Assert.Equal(!drive, offered.Contains(FolderStateChange.Respect));
    }

    /// <summary>A notice identifies the same Drive folder and account as the editor, even outside the trial.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task The_notice_names_the_saved_Drive_folder_and_account(bool reset)
    {
        var owner = Views.PairsPageTests.ServicePair(true);
        var host = new Views.PairsPageTests.NamedAccountHost(new([owner]));
        var external = new RecordingExternalActions();
        var accounts = new ConnectionsViewModel(host, external);
        var notices = new NoticesViewModel(host, dialogs, external, accounts: accounts);
        var editor = new PairsViewModel(host, dialogs, external, accounts);
        await accounts.LoadAccounts();
        dialogs.ConfirmResult = false;
        var target = new NoticeTarget("a", "Pair A", new(null, nameof(global::SyncShark.Core.Contracts.TextKey.FailRootChanged)), false);
        await (reset ? notices.ResetRoots : notices.KeepRoots).ExecuteAsync(target);
        var question = Assert.Single(dialogs.Confirmations);
        await (reset ? editor.ResetRoots : editor.KeepRoots).ExecuteAsync();
        Assert.Equal(dialogs.Confirmations.Last().Message, question.Message);
        Assert.Contains("Google Drive (folder-id)", question.Message);
        Assert.Contains("Account A (account)", question.Message);
    }

    /// <summary>The row names the file and keeps where and why below it.</summary>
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

    /// <summary>One notice left is named in the singular.</summary>
    [Fact]
    public async Task One_current_notice_is_named_in_the_singular()
    {
        var host = new ReleasedCommandHost([pair]); host.Items("p").Add(TestHost.Notice("a","a",null));
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions()); vm.SelectedPairId=pair.Definition.Id; await vm.Load;
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load; vm.Ignored = true; await vm.Load;
        await vm.Restore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Equal("1 restored to current notices · 1 current notice",vm.ActionText);
    }

    /// <summary>The in-memory host distinguishes bulk actions from list reads.</summary>
    [Fact]
    public async Task Ignore_and_restore_visit_each_reason_and_report_zero_open_without_moving_rows_between_pairs()
    {
        var host = new ReleasedCommandHost([pair,TestHost.Pair("b","Pair B",@"C:\B","/B","account")]);
        foreach (var path in new[] { "a", "b" }) host.Items("p").Add(TestHost.Notice(path,path,null));
        host.Items("b").Add(TestHost.Notice("B","a",null));
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions()); vm.SelectedPairId=pair.Definition.Id; await vm.Load;
        await vm.Ignore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Empty(vm.ActivityRows); Assert.Equal("2 notices ignored. You can find them under Filters, Show, Ignored notices. · 0 current notices",vm.ActionText);
        vm.Ignored = true; await vm.Load; Assert.Null(vm.ActionText);
        await vm.Restore.ExecuteAsync(vm.Choices); await vm.Load;
        Assert.Empty(vm.ActivityRows); Assert.Equal("2 restored to current notices · 2 current notices",vm.ActionText);
        vm.SelectedPairId = "b"; await vm.Load; Assert.Null(vm.ActionText); Assert.False(Assert.Single(host.Items("b")).Hidden);
    }

    /// <summary>A good read leaves an action's own error in place.</summary>
    [Fact]
    public async Task Successful_notice_read_clears_only_the_read_error()
    {
        var host=new ReleasedCommandHost([pair]); host.Items(pair.Definition.Id).Add(TestHost.Notice("notice","file",null));
        var vm = new NoticesViewModel(host,dialogs, new RecordingExternalActions()); vm.ShowVisible(pair); vm.Detail=vm.ToRow(pair,host.Items(pair.Definition.Id)[0].Item,false);
        vm.Ignore.Execute(null); Assert.Null(vm.ErrorMessage);
        vm.Ignored=true; await vm.Load; Assert.Single(vm.ActivityRows);
        vm.Detail=vm.ActivityRows.Single(); host.Present=false; await vm.Restore.ExecuteAsync();
        var action=vm.ErrorMessage; Assert.False(string.IsNullOrEmpty(action));
        vm.Refresh(); await vm.Load; Assert.Equal("Could not refresh notices: Sync Shark isn't running. Try again.",vm.ReadError); Assert.NotNull(vm.SavesError); Assert.Single(vm.ActivityRows);
        host.Present=true; vm.RefreshRead.Execute(null); await vm.Load; Assert.Single(vm.ActivityRows); Assert.Null(vm.ReadError); Assert.Null(vm.SavesError); Assert.Equal(action,vm.ErrorMessage);
    }

    /// <summary>An exclusion made from a notice is the editor's exclusion too.</summary>
    [Fact]
    public async Task Notice_and_editor_share_confirmed_changes_without_touching_other_rules()
    {
        var host = new ReleasedCommandHost([pair]); host.Items(pair.Definition.Id).Add(TestHost.Notice("unchanged notice", "doc/a", null)); await host.Call("pair.setExclusion",new SetExclusion(pair.Definition.Id,[new("keep",FolderStateChange.NotSynced)])); var editor = TestHost.Editor(host, dialogs);
        var notices = new NoticesViewModel(host,dialogs, new RecordingExternalActions()); notices.ShowVisible(pair); notices.Detail=notices.ToRow(pair,host.Items(pair.Definition.Id)[0].Item,false);
        await notices.Exclude.ExecuteAsync(); Assert.Contains(host.Pairs.Single().Definition.Rules.Exclusions,e=>e.Path=="doc/a"); editor.Refresh(); await editor.LoadExclusions(); Assert.Contains(editor.ExcludedPaths,row=>row.Title=="doc/a");
        await FolderPairs.PairsViewModelTests.Click(editor,"local","doc/a"); await FolderPairs.PairsViewModelTests.Click(editor,"remote","doc/a"); Assert.Equal(2,host.Pairs.Single().Definition.Rules.Exclusions.Count);
        await editor.Save.ExecuteAsync(); Assert.Equal("keep",Assert.Single(host.Pairs.Single().Definition.Rules.Exclusions).Path); Assert.Single(host.Items(pair.Definition.Id));
    }

    /// <summary>Delete needs a visible row with a path and a version.</summary>
    [Fact]
    public async Task Pathless_or_hidden_rows_cannot_delete_and_cancel_sends_nothing()
    {
        var host = new ReleasedCommandHost(new[] { pair }); var notices = new NoticesViewModel(host, dialogs, new RecordingExternalActions()); notices.ShowVisible(pair);
        host.Items(pair.Definition.Id).Add(TestHost.Notice("pair problem",null,"opaque")); notices.Detail = notices.ToRow(pair,host.Items(pair.Definition.Id)[0].Item,false); Assert.False(notices.Retry.CanExecute(null)); Assert.False(notices.Delete.CanExecute(null));
        host.Items(pair.Definition.Id).Add(TestHost.Notice("versioned","file","opaque")); notices.Detail = notices.ToRow(pair,host.Items(pair.Definition.Id)[1].Item,false); dialogs.ConfirmResult = false;
        var before = host.Sends; notices.Delete.Execute(null); Assert.True(Assert.Single(dialogs.Confirmations).IsDestructive); Assert.Equal(before,host.Sends); Assert.Equal(2,host.Items(pair.Definition.Id).Count);
        notices.Ignore.Execute(null); notices.Ignored = true; await notices.Load;
        notices.Detail = Assert.Single(notices.ActivityRows); Assert.False(notices.Delete.CanExecute(null));
        notices.Restore.Execute(null); notices.Ignored=false; await notices.Load; Assert.Equal(2,notices.ActivityRows.Count);
    }

    /// <summary>One click without a question sends the row, and only success says that this PC's version is used.</summary>
    [Theory, InlineData(nameof(global::SyncShark.Core.Contracts.TextKey.InfoNewestRemoteWon)), InlineData(nameof(global::SyncShark.Core.Contracts.TextKey.InfoTieRemoteWon))]
    public async Task Use_this_version_asks_nothing_and_tells_the_result(string won)
    {
        var host = new ReleasedCommandHost([pair]); var sent = new PairsViewModelTests.RecordingHost(host);
        host.Items(pair.Definition.Id).Add((new("file",won,"won",Actions:[NoticeOffer.UseThisVersion,NoticeOffer.Ignore]),false)); host.Items(pair.Definition.Id).Add((new("other",won,"won",Actions:[NoticeOffer.Ignore]),false));
        var n = new NoticesViewModel(sent,dialogs,new RecordingExternalActions()); n.ShowVisible(pair);
        n.Detail = n.ToRow(pair,host.Items(pair.Definition.Id)[1].Item,false); Assert.False(n.UseThisVersion.CanExecute(null)); Assert.False(n.UseThisVersion.CanExecute(n.Choices));
        n.Detail = n.ToRow(pair,host.Items(pair.Definition.Id)[0].Item,false); await n.UseThisVersion.ExecuteAsync();
        Assert.Equal(new ItemPath(pair.Definition.Id,"file",won),Assert.Single(sent.Sent)); Assert.Equal(HostMethods.ItemUseThisVersion,Assert.Single(sent.Methods)); Assert.Empty(dialogs.Confirmations); Assert.Null(n.ErrorMessage);
        Assert.StartsWith("Restored this PC's version. The Dropbox version is in the private recovery bin, unless it was online-only.",n.ActionText);
        host.Items(pair.Definition.Id).Clear(); await n.UseThisVersion.ExecuteAsync();
        Assert.Null(n.ActionText); Assert.EndsWith("Sync Shark did not complete the change.",n.ErrorMessage);
        Assert.Equal("Nothing was changed: this PC's version is no longer in the private recovery bin.",HostOutcomeText.Display(new(ApiResult.Refused,Refusal:global::SyncShark.Core.Contracts.TextKey.KeptVersionGone)));
    }

    /// <summary>The answer comes after another pair was selected: that pair's page does not say that a version was used.</summary>
    [Theory, InlineData("b"), InlineData("p")]
    public async Task A_late_answer_of_Use_this_version_stays_with_the_selection_it_was_clicked_in(string shown)
    {
        const string won = nameof(global::SyncShark.Core.Contracts.TextKey.InfoNewestRemoteWon);
        var host = new ReleasedCommandHost([pair,TestHost.Pair("b","Pair B",@"C:\B","/B","account")]); host.Items("p").Add((new("file",won,"won",Actions:[NoticeOffer.UseThisVersion]),false));
        var n = new NoticesViewModel(host,dialogs,new RecordingExternalActions()); n.SelectedPairId = "p"; await n.Load;
        var held = new TaskCompletionSource(); host.HoldReplies = held.Task;
        var click = n.UseThisVersion.ExecuteAsync(Assert.Single(n.ActivityRows).Target); Assert.False(click.IsCompleted);
        host.HoldReplies = null;
        n.SelectedPairId = shown; await n.Load;
        held.SetResult(); await click;
        Assert.Equal(shown == "p",n.ActionText != null); Assert.Null(n.ErrorMessage);
    }

    /// <summary>An unknown result is told, never sent again.</summary>
    [Fact]
    public async Task Lost_delete_is_sent_once_and_not_replayed_on_refresh()
    {
        var host = new ReleasedCommandHost(new[] {pair}); var sent = new PairsViewModelTests.RecordingHost(host); host.Items(pair.Definition.Id).Add(TestHost.Notice("refusal","file","v1")); var n = new NoticesViewModel(sent,dialogs, new RecordingExternalActions()); n.ShowVisible(pair); n.Detail = n.ToRow(pair,host.Items(pair.Definition.Id)[0].Item,false);
        host.LoseNextReply=true; n.Delete.Execute(null); Assert.Empty(host.Items(pair.Definition.Id)); Assert.Contains("Couldn't confirm the result",n.ErrorMessage);
        Assert.True(Assert.Single(dialogs.Confirmations).IsDestructive); Assert.Equal(new DeleteRefusedVersion(pair.Definition.Id,"file","v1"),Assert.Single(sent.Sent));
        n.Refresh(); await n.Load;
        Assert.Null(n.ReadError); Assert.Contains(sent.Sent,input=>input is ItemList);
        Assert.Single(sent.Sent.OfType<DeleteRefusedVersion>()); Assert.Single(dialogs.Confirmations);
    }
}
