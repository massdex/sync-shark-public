using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>A dialog service that records requests and returns scripted answers.</summary>
public sealed class RecordingDialogService : IDialogService
{
    /// <summary>The answer <see cref="Confirm"/> returns.</summary>
    public string? ExclusionSideAnswer { get; set; }
    public List<(string Pair, string Path)> SidePrompts { get; } = new();
    public string? ChooseExclusionSide(string pairId, string path) { SidePrompts.Add((pairId, path)); return ExclusionSideAnswer; }
    public DraftChoice DraftAnswer { get; set; } = DraftChoice.Cancel;
    public DraftChoice ResolveDraft() => DraftAnswer;
    public bool? Choose(ConfirmRequest request) { Confirmations.Add(request); return null; }
    public bool ConfirmResult { get; set; } = true;



    public string? FileToPick { get; set; }
    public string? PickFile(string? initialPath) => FileToPick;
    /// <summary>The folder <see cref="PickFolder"/> returns.</summary>
    public string? FolderToPick { get; set; }

    /// <summary>Every confirmation requested.</summary>
    public List<ConfirmRequest> Confirmations { get; } = [];


    /// <summary>Every Add pair dialog shown.</summary>
    public List<AddPairViewModel> AddPairDialogs { get; } = [];


    /// <inheritdoc />
    public bool Confirm(ConfirmRequest request)
    {
        Confirmations.Add(request);
        return ConfirmResult;
    }


    /// <inheritdoc />
    public void ShowAddPair(AddPairViewModel viewModel)
    {
        AddPairDialogs.Add(viewModel);
    }

    /// <inheritdoc />
    public string? PickFolder(string? initialPath)
    {
        return FolderToPick;
    }
}
