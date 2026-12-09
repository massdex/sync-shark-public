using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Option = Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow.Option;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>The two first-sync choices belong to this action, not the pair.</summary>
public sealed class SyncChoices : ObservableObject
{
    private FirstSyncOption differs=FirstSyncOption.Choices.Single(o=>o.Rule==FirstSyncChoice.DefaultDiffers);
    private Option oneSide=Choice(FirstSyncChoice.DefaultOneSide);
    public IReadOnlyList<FirstSyncOption> DiffersOptions => FirstSyncOption.Choices;
    public FirstSyncOption Differs { get => differs; set { if (value != null && SetProperty(ref differs,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    public string DiffersValue => FirstSyncChoice.DiffersValue(differs.Rule);
    public IReadOnlyList<Option> OneSideOptions { get; } = FirstSyncChoice.OneSide.Select(Choice).ToArray();
    public Option OneSide { get => oneSide; set { if (value != null && OneSideOptions.Contains(value) && SetProperty(ref oneSide,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    /// <summary>The engine's reason these two choices cannot be used together, shown in place of their effect; otherwise the effect.</summary>
    public string OneSideEffect => FirstSyncChoice.Effect(Differs.Rule, OneSide.Value, Text.DesktopText.Device, Text.DesktopText.Bin);
    private static Option Choice(string value) => new(value, FirstSyncChoice.OneSideText(value));
}
