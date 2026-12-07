using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>One first-sync choice and the words the dialog shows for it.</summary>
public sealed record FirstSyncOption(FirstSyncRule Rule, string Text)
{
    internal static FirstSyncOption For(PairDef pair) => Choices.Single(o => o.Rule == (FirstSyncRule)pair.FirstSyncPolicy);

    internal static readonly FirstSyncOption[] Choices = [
        new(FirstSyncRule.NewestWins, DesktopText.Get("FirstSyncNewest")),
        new(FirstSyncRule.ThisPcWins, DesktopText.Get("FirstSyncThisPc")),
        new(FirstSyncRule.DropboxWins, DesktopText.Get("FirstSyncDropbox"))];
}
