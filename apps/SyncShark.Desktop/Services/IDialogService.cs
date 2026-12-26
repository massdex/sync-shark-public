using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The view-model side of dialogs, folder picking and messages; WPF implements it, tests fake it.</summary>
public interface IDialogService
{
    /// <summary>Shows a confirmation whose safe default is the cancel button.</summary>
    bool Confirm(ConfirmRequest request);
    bool ConfirmFolders(FolderSave form);
    /// <summary>Shows the shared rename preview; true confirms the lines it admits.</summary>
    bool ConfirmRename(Massdex.SyncShark.Desktop.ViewModels.Notices.RenameForm form);

    /// <summary>Asks whether to save the current draft, discard it, or cancel leaving the editor.</summary>
    DraftChoice ResolveDraft();
    bool? Choose(ConfirmRequest request);

    /// <summary>Returns the selected file, or null on cancel.</summary>
    string? PickFile(string? initialPath);
    /// <summary>Returns the local files chosen for upload.</summary>
    string[] PickFiles()=>PickFile(null) is {} path?[path]:[];
    /// <summary>Prompts for a replacement name using the current name as the default; null when the user cancels.</summary>
    string? FileName(string current)=>null;

    /// <summary>Shows the Windows folder picker, with a title of its own when one is given, and returns the chosen path, or null.</summary>
    string? PickFolder(string? initialPath, string? title = null);
}
