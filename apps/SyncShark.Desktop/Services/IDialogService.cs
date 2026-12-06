using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The view-model side of dialogs, folder picking and messages; WPF implements it, tests fake it.</summary>
public interface IDialogService
{
    /// <summary>Shows a confirmation whose safe default is the cancel button.</summary>
    bool Confirm(ConfirmRequest request);

    /// <summary>Asks whether to save the current draft, discard it, or cancel leaving the editor.</summary>
    DraftChoice ResolveDraft();
    bool? Choose(ConfirmRequest request);

    /// <summary>Asks which copy to exclude for this exact pair and path; null means cancel.</summary>
    string? ChooseExclusionSide(string pairId, string path);

    /// <summary>Shows Add pair modally; the view model holds the created pair ID.</summary>
    void ShowAddPair(AddPairViewModel viewModel);


    /// <summary>Returns the selected file, or null on cancel.</summary>
    string? PickFile(string? initialPath);

    /// <summary>Shows the Windows folder picker and returns the chosen path, or null.</summary>
    string? PickFolder(string? initialPath);
}
