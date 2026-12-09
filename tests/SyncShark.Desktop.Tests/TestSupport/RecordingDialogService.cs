using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>A dialog service that records requests and returns scripted answers.</summary>
public sealed class RecordingDialogService : IDialogService
{
    public DraftChoice DraftAnswer { get; set; } = DraftChoice.Cancel;
    /// <summary>How many times the unsaved-edit question was asked.</summary>
    public int DraftQuestions { get; private set; }
    public DraftChoice ResolveDraft() { DraftQuestions++; return DraftAnswer; }
    public bool? Choose(ConfirmRequest request) { Confirmations.Add(request); return null; }
    public Func<FolderSave,bool>? EditFolders {get;set;}
    public bool ConfirmFolders(FolderSave form) => EditFolders?.Invoke(form) ?? ConfirmResult;
    public bool ConfirmResult { get; set; } = true;
    /// <summary>Edits or inspects each rename preview before answering it.</summary>
    public Func<Massdex.SyncShark.Desktop.ViewModels.Notices.RenameForm,bool>? EditRename {get;set;}
    public bool ConfirmRename(Massdex.SyncShark.Desktop.ViewModels.Notices.RenameForm form) => EditRename?.Invoke(form) ?? ConfirmResult;



    public string? FileToPick { get; set; }
    public string? PickFile(string? initialPath) => FileToPick;
    /// <summary>The folder <see cref="PickFolder"/> returns.</summary>
    public string? FolderToPick { get; set; }

    /// <summary>Every confirmation requested.</summary>
    public List<ConfirmRequest> Confirmations { get; } = [];


    /// <summary>Every Add pair dialog shown.</summary>


    /// <inheritdoc />
    public bool Confirm(ConfirmRequest request)
    {
        Confirmations.Add(request);
        return ConfirmResult;
    }



    /// <inheritdoc />
    public string? PickFolder(string? initialPath)
    {
        return FolderToPick;
    }
}
