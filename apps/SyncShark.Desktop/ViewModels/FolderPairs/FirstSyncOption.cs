using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>One first-sync choice and the words the dialog shows for it.</summary>
public sealed record FirstSyncOption(FirstRunPolicy Rule, string Text)
{

    internal static readonly FirstSyncOption[] Choices = [
        new(FirstRunPolicy.NewestWins, DesktopText.Get("FirstSyncNewest")),
        new(FirstRunPolicy.LocalWins, DesktopText.Get("FirstSyncThisPc")),
        new(FirstRunPolicy.DropboxWins, DesktopText.Get("FirstSyncDropbox"))];
}
