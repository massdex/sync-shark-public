using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>One confirmation the Desktop asks before a change the user may not intend.</summary>
public sealed record ConfirmRequest(
    string Title,
    string Message,
    string ConfirmText,
    string CancelText,
    bool IsDestructive, string? AlternateText = null, bool IsAlternateDestructive = false, ViewModels.FolderPairs.SyncChoices? Choices=null)
{
    /// <summary>Deleting a refused PC version, titled and confirmed by the action's own label.</summary>
    internal static ConfirmRequest DeletePcFile(string label, string pair, string path) => new(label,
        DesktopText.Format("DeleteConfirmation", pair, path), label, DesktopText.Get("CancelSafe"), true);
}
