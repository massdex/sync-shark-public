using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>The two first-sync choices belong to this action, not the pair.</summary>
public sealed class SyncChoices : ObservableObject
{
    private FirstSyncOption differs=FirstSyncOption.Differs.Single(o=>o.Rule==FirstSyncChoice.DefaultDiffers);
    private FirstSyncOption oneSide=FirstSyncOption.OneSide.Single(o=>o.Value==FirstSyncChoice.DefaultOneSide);
    public IReadOnlyList<FirstSyncOption> DiffersOptions => FirstSyncOption.Differs;
    public FirstSyncOption Differs { get => differs; set { if (value != null && SetProperty(ref differs,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    public string DiffersValue => differs.Value;
    /// <summary>The answers offered for items on only one side.</summary>
    public IReadOnlyList<FirstSyncOption> OneSideOptions => FirstSyncOption.OneSide;
    /// <summary>The chosen answer to "for items on only one side"; an answer that is not offered is ignored.</summary>
    public FirstSyncOption OneSide { get => oneSide; set { if (value != null && OneSideOptions.Contains(value) && SetProperty(ref oneSide,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    /// <summary>Whether the choices are for a folder that syncs again, not for a pair's first sync.</summary>
    internal bool Rejoin { get; init; }
    /// <summary>The engine's reason these two choices cannot be used together, shown in place of their effect; otherwise the effect.</summary>
    public string OneSideEffect => FirstSyncChoice.Effect(Differs.Rule, OneSide.Value, Text.DesktopText.Device, Rejoin);
}
