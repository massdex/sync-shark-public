using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Retains the list container when the host updates a pair snapshot.</summary>
public sealed class PairRow(PairInfo initial) : ObservableObject
{
    private PairInfo facts=initial;
    /// <summary>The latest snapshot for this row.</summary>
    public PairInfo Facts { get=>facts; internal set { if(SetProperty(ref facts,value)) { OnPropertyChanged(nameof(IsSaved)); OnPropertyChanged(nameof(SaveFirst)); OnPropertyChanged(nameof(IsSyncing)); OnPropertyChanged(nameof(SwitchTip)); } } }
    /// <summary>Whether the host has created this pair; actions on the pair itself need it.</summary>
    public bool IsSaved => facts.Definition.Id.Length!=0;
    /// <summary>Why a pair action is unavailable, or null when the pair is saved.</summary>
    public string? SaveFirst => IsSaved ? null : Text.DesktopText.Get("SavePairFirst");
    /// <summary>Whether this card's name box is open.</summary>
    public bool IsRenaming { get => renaming; internal set => SetProperty(ref renaming, value); }
    private bool renaming;
    /// <summary>Whether the pair is syncing, which is what its card switch shows; a paused pair is not.</summary>
    public bool IsSyncing => !facts.Definition.Rules.Paused;
    /// <summary>What the card switch does now, or why it is unavailable.</summary>
    public string SwitchTip => SaveFirst ?? Text.DesktopText.Get(IsSyncing ? "PairSyncingTip" : "PairPausedTip");
}
