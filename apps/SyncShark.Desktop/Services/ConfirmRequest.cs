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
    internal static ConfirmRequest DeletePcFile(string pair, string path) => new(DesktopText.Get("NoticeDelete"),
        DesktopText.Format("DeleteConfirmation", pair, path), DesktopText.Get("NoticeDelete"), DesktopText.Get("CancelSafe"), true);
}
