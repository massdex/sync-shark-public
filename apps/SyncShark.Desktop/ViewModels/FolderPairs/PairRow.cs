using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Retains the list container when the host updates a pair snapshot.</summary>
public sealed class PairRow(PairInfo initial) : ObservableObject
{
    private PairInfo facts=initial;
    /// <summary>The latest snapshot for this row.</summary>
    public PairInfo Facts { get=>facts; internal set { if(SetProperty(ref facts,value)) { OnPropertyChanged(nameof(IsSaved)); OnPropertyChanged(nameof(SaveFirst)); OnPropertyChanged(nameof(IsSyncing)); OnPropertyChanged(nameof(SwitchTip)); } } }
    /// <summary>Whether the host has created this pair; actions on the pair itself need it.</summary>
    public bool IsSaved => !PairDraft.IsUnsaved(facts.Definition);
    /// <summary>Why a pair action is unavailable, or null when the pair is saved.</summary>
    public string? SaveFirst => IsSaved ? null : ClientText.Get(ClientKey.SavePairFirst);
    /// <summary>Whether this card's name box is open.</summary>
    public bool IsRenaming { get => renaming; internal set => SetProperty(ref renaming, value); }
    private bool renaming;
    /// <summary>The name typed for this card and not yet saved, or null; it stays with this card whichever card's name box is open.</summary>
    internal string? PendingName { get; set; }
    /// <summary>The rename of this card being sent to the host, or null.</summary>
    internal Task<bool>? NameSend { get; set; }
    /// <summary>Whether the pair is syncing, which is what its card switch shows; a paused pair is not.</summary>
    public bool IsSyncing => !facts.Definition.Rules.Paused;
    /// <summary>What the card switch does now, or why it is unavailable.</summary>
    public string SwitchTip => SaveFirst ?? ClientText.Get(IsSyncing ? ClientKey.PairSyncingTip : ClientKey.PairPausedTip);
}
