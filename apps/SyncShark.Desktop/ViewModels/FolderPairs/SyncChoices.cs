using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Option = Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow.Option;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>The two first-sync choices belong to this action, not the pair.</summary>
public sealed class SyncChoices : ObservableObject
{
    private static readonly Option Respect = new(FolderStateChange.Respect, "RespectDeletes"), Keep = new(FolderStateChange.Keep, "KeepEverything"), Match = new(FolderStateChange.Match, "MatchExactly");
    private static readonly global::SyncShark.Core.Contracts.EngineSettings Defaults=global::SyncShark.Core.Contracts.SettingsParser.Load();
    private FirstSyncOption differs=FirstSyncOption.Choices.Single(o=>o.Rule==Defaults.DefaultFirstRunPolicy);
    private Option oneSide=Defaults.DefaultOneSidePolicy switch { global::SyncShark.Core.Contracts.OneSidePolicy.KeepEverything=>Keep, global::SyncShark.Core.Contracts.OneSidePolicy.MatchExactly=>Match, _=>Respect };
    public IReadOnlyList<FirstSyncOption> DiffersOptions => FirstSyncOption.Choices;
    public FirstSyncOption Differs { get => differs; set { if (value != null && SetProperty(ref differs,value)) { if (value.Rule == FirstRunPolicy.NewestWins && OneSide == Match) OneSide=Respect; OnPropertyChanged(nameof(OneSideOptions)); OnPropertyChanged(nameof(OneSideEffect)); } } }
    public string DiffersValue => differs.Rule switch { FirstRunPolicy.LocalWins => "pc", FirstRunPolicy.DropboxWins => "dropbox", _ => "newest" };
    private bool CanMatch => Differs.Rule != FirstRunPolicy.NewestWins;
    public IReadOnlyList<Option> OneSideOptions => [Keep, Respect, CanMatch?Match:Match with {Enabled=false}];
    public Option OneSide { get => oneSide; set { if (value is { Enabled:true } && OneSideOptions.Contains(value) && SetProperty(ref oneSide,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    public string OneSideEffect => Text.DesktopText.Get(OneSide == Match ? Differs.Rule == FirstRunPolicy.LocalWins ? "MatchPcEffect" : "MatchDropboxEffect" : OneSide == Respect ? "RespectEffect" : "KeepEverythingEffect");
}
