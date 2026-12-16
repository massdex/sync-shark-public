using System.IO;
using SyncShark.Cli.Shared;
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
    public bool ConfirmFolders(FolderSave form) => new FolderSaveWindow { Owner=Application.Current?.MainWindow, DataContext=form }.ShowDialog()==true;
    public bool ConfirmRename(Massdex.SyncShark.Desktop.ViewModels.Notices.RenameForm form) => new Views.Notices.RenameWindow { Owner=Application.Current?.MainWindow, DataContext=form }.ShowDialog()==true;
    public bool Confirm(ConfirmRequest request) => Choose(request) == true;

    /// <summary>Asks whether to save the current draft, discard it, or cancel leaving the editor.</summary>
    public DraftChoice ResolveDraft()
    {
        var choice = ConfirmWindow.Ask(new(DesktopText.Get("UnsavedRules"), DesktopText.Get("SaveRulesPrompt"), DesktopText.Get("SaveRules"), DesktopText.Get("Cancel"), false, DesktopText.Get("DiscardRules"), IsAlternateDestructive: true));
        return choice switch { true => DraftChoice.Save, false => DraftChoice.Discard, null => DraftChoice.Cancel };
    }

    /// <inheritdoc />
    /// <summary>Displays the Add dialog; its view model retains the creation result.</summary>

    /// <inheritdoc />
    public string[] PickFiles(){var dialog=new OpenFileDialog{Multiselect=true,Title=ClientText.Get(ClientKey.ChooseFileTitle)};return Pick(dialog,nameof(ClientKey.ChooseFileTitle))?dialog.FileNames:[];}
    /// <summary>Prompts for a replacement name using the current name as the default.</summary>
    public string? FileName(string current)=>Microsoft.VisualBasic.Interaction.InputBox(ClientText.Get(ClientKey.Name),ClientText.Get(ClientKey.Rename),current);
    /// <summary>Opens the local file picker with the supplied initial path.</summary>
    public string? PickFile(string? initialPath)
    {
        var dialog = new OpenFileDialog { InitialDirectory = initialPath, Title = ClientText.Get(ClientKey.ChooseFileTitle) };
        return Pick(dialog,nameof(ClientKey.ChooseFileTitle)) ? dialog.FileName : null;
    }

    /// <summary>Returns the selected local folder, or null when the picker is cancelled.</summary>
    public string? PickFolder(string? initialPath)
    {
        var dialog = new OpenFolderDialog
        {
            Title = ClientText.Format(ClientKey.ChoosePcFolderTitle, DesktopText.Device),
            Multiselect = false,
        };
        if (!string.IsNullOrEmpty(initialPath) && Directory.Exists(initialPath))
        {
            dialog.InitialDirectory = initialPath;
        }

        return Pick(dialog,nameof(ClientKey.ChooseFolderTitle)) ? dialog.FolderName : null;
    }
    private static bool Pick(CommonDialog dialog,string action) {
        try { var selected = dialog.ShowDialog() == true; LogFiles.Result(action,selected ? ApiResult.Success.Status : LogFiles.Stopped); return selected; }
        catch (Exception error) { LogFiles.Result(action,error.GetType().Name); throw; }
    }
}
