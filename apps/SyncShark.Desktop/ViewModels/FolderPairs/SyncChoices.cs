using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Host.Contracts;
using OneSidePolicy = SyncShark.Core.Contracts.OneSidePolicy;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>The two first-sync choices belong to this action, not the pair.</summary>
public sealed class SyncChoices : ObservableObject
{
    private FirstSyncOption differs=FirstSyncOption.Differs.Single(o=>o.Rule==FirstSyncChoice.DefaultDiffers);
    private FirstSyncOption oneSide=FirstSyncOption.OneSide.Single(o=>o.Value==FirstSyncChoice.DefaultOneSide);
    public IReadOnlyList<FirstSyncOption> DiffersOptions => Service == ClientKey.GoogleDrive ? FirstSyncOption.DriveDiffers : FirstSyncOption.Differs;
    public FirstSyncOption Differs { get => differs; set { if (value != null && SetProperty(ref differs,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    public string DiffersValue => differs.Value;
    private static OneSidePolicy Policy(FirstSyncOption option) => FolderStateChange.Policy(FolderStateChange.OneSideChoices,option.Value);
    /// <summary>The pair's service, whose words the choices use; Google Drive cannot say what was deleted before, so Respect Deletes is not offered.</summary>
    internal ClientKey Service { get; init; } = ClientKey.Dropbox;
    /// <summary>The answers offered for items on only one side.</summary>
    public IReadOnlyList<FirstSyncOption> OneSideOptions => Service == ClientKey.GoogleDrive
        ? FirstSyncOption.OneSide.Where(o=>Policy(o)!=OneSidePolicy.RespectDeletes).ToArray()
        : FirstSyncOption.OneSide;
    /// <summary>The chosen answer to "for items on only one side"; an answer that is not offered is ignored.</summary>
    public FirstSyncOption OneSide {
        get {
            var offered=OneSideOptions;
            return offered.Contains(oneSide) ? oneSide : offered.Single(o=>Policy(o)==OneSidePolicy.KeepEverything);
        }
        set {
            if (value == null || !OneSideOptions.Contains(value)) return;
            if (SetProperty(ref oneSide,value)) OnPropertyChanged(nameof(OneSideEffect));
        }
    }
    /// <summary>Whether the choices are for a folder that syncs again, not for a pair's first sync.</summary>
    internal bool Rejoin { get; init; }
    /// <summary>The engine's reason these two choices cannot be used together, shown in place of their effect; otherwise the effect.</summary>
    public string OneSideEffect => FirstSyncChoice.Effect(Differs.Rule, OneSide.Value, Text.DesktopText.Device, Rejoin, service: Service);
}
