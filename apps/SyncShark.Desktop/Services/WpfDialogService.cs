using System.IO;
using System.Windows;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Dialogs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Microsoft.Win32;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The WPF dialogs and folder picker behind <see cref="IDialogService"/>.</summary>
public sealed class WpfDialogService : IDialogService
{
    /// <inheritdoc />
    /// <summary>Shows a confirmation with Cancel as the safe default.</summary>
    public bool? Choose(ConfirmRequest request) => ConfirmWindow.Ask(request);
    public bool Confirm(ConfirmRequest request) => Choose(request) == true;

    /// <inheritdoc />
    /// <summary>Asks which copy to exclude for this exact pair and path; null means cancel.</summary>
    public string? ChooseExclusionSide(string pairId, string path)
    {
        var choice = ConfirmWindow.Ask(new(DesktopText.Get("NoticeExclude"), DesktopText.Format("ChooseExclusionSide", pairId, path), DesktopText.Get("LocalSide"), DesktopText.Get("Cancel"), false, DesktopText.Get("DropboxSide")));
        return choice switch { true => "local", false => "dropbox", _ => null };
    }

    /// <summary>Asks whether to save the current draft, discard it, or cancel leaving the editor.</summary>
    public DraftChoice ResolveDraft()
    {
        var choice = ConfirmWindow.Ask(new(DesktopText.Get("UnsavedRules"), DesktopText.Get("SaveRulesPrompt"), DesktopText.Get("SaveRules"), DesktopText.Get("Cancel"), false, DesktopText.Get("DiscardRules")));
        return choice switch { true => DraftChoice.Save, false => DraftChoice.Discard, null => DraftChoice.Cancel };
    }

    /// <inheritdoc />
    /// <summary>Displays the Add dialog; its view model retains the creation result.</summary>
    public void ShowAddPair(AddPairViewModel viewModel)
    {
        var window = new AddPairWindow
        {
            DataContext = viewModel,
            Owner = Application.Current?.MainWindow,
        };
        window.ShowDialog();
    }

    /// <inheritdoc />
    public string? PickFile(string? initialPath)
    {
        var dialog = new OpenFileDialog { InitialDirectory = initialPath, Title = DesktopText.Get("ChooseFile") };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>Returns the selected local folder, or null when the picker is cancelled.</summary>
    public string? PickFolder(string? initialPath)
    {
        var dialog = new OpenFolderDialog
        {
            Title = DesktopText.Get("ChooseFolderTitle"),
            Multiselect = false,
        };
        if (!string.IsNullOrEmpty(initialPath) && Directory.Exists(initialPath))
        {
            dialog.InitialDirectory = initialPath;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
