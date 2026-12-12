using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

public sealed class DuplicatePairDraftTests
{
    [Fact]
    public async Task Duplicate_prefills_creation_fields_without_adding_or_modifying_a_pair()
    {
        var source = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "a");
        source = source with { Definition = source.Definition with { Rules=source.Definition.Rules with {FirstSyncs=[new("",global::SyncShark.Core.Contracts.FirstRunPolicy.DropboxWins,global::SyncShark.Core.Contracts.OneSidePolicy.KeepEverything)]} } };
        var host = new ReleasedCommandHost([source]); var dialogs = new RecordingDialogService(); var external = new RecordingExternalActions();
        var pairs = new PairsViewModel(host, dialogs, external, new(host, external));
        await pairs.Add.ExecuteAsync(source.Definition);
        var draft = pairs.Selected!.Definition; Assert.Empty(draft.Id);
        Assert.Equal(source.Definition.Name, pairs.NameDraft); Assert.Equal(source.Definition.LocalRoot, draft.LocalRoot);
        Assert.Equal(source.Definition.RemoteRoot, draft.RemoteRoot); Assert.Equal(source.Definition.ConnectionId, pairs.Account);
        Assert.Equal(FirstRunPolicy.NewestWins, pairs.EditorChoices.Differs.Rule); Assert.Equal(FolderStateChange.Respect,pairs.EditorChoices.OneSide.Value);
        Assert.Equal(source.Definition, Assert.Single(host.Pairs).Definition);
    }

    [Fact]
    public async Task Duplicating_a_pair_under_another_account_leaves_the_Dropbox_folder_to_choose()
    {
        var source = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "a");
        var host = new ReleasedCommandHost([source]); var external = new RecordingExternalActions();
        var pairs = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        await host.Call("account.disconnect", new AccountId("a")); await host.Call("account.connect", new Empty()); await pairs.Accounts.LoadAccounts();
        await pairs.Add.ExecuteAsync(source.Definition);
        Assert.NotEqual("a", pairs.Account); Assert.Empty(pairs.Selected!.Definition.RemoteRoot); Assert.Equal("/",Assert.Single(pairs.RemoteTree).Name);
    }
}
