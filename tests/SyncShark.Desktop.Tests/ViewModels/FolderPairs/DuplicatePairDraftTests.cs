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
        var draft = Assert.IsType<AddPairViewModel>(pairs.Creation);
        Assert.Equal(source.Definition.Name, draft.NameText); Assert.Equal(source.Definition.LocalRoot, draft.LocalRoot);
        Assert.Equal(source.Definition.RemoteRoot, draft.DropboxPath); Assert.Equal(source.Definition.ConnectionId, draft.SelectedAccount);
        Assert.Equal(FirstSyncRule.NewestWins, draft.Choices.Differs.Rule); Assert.Equal(FolderStateChange.Respect,draft.Choices.OneSide.Value);
        Assert.Equal(source.Definition, Assert.Single(host.Pairs).Definition); Assert.False(draft.Created);
    }
}
