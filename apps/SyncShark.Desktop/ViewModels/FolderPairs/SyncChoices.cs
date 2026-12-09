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
    public FirstSyncOption Differs { get => differs; set { if (value != null && SetProperty(ref differs,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    public string DiffersValue => differs.Rule switch { FirstRunPolicy.LocalWins => "pc", FirstRunPolicy.DropboxWins => "dropbox", _ => "newest" };
    public IReadOnlyList<Option> OneSideOptions { get; } = [Keep, Respect, Match];
    public Option OneSide { get => oneSide; set { if (value != null && OneSideOptions.Contains(value) && SetProperty(ref oneSide,value)) OnPropertyChanged(nameof(OneSideEffect)); } }
    private global::SyncShark.Core.Contracts.OneSidePolicy OneSidePolicy => OneSide == Match ? global::SyncShark.Core.Contracts.OneSidePolicy.MatchExactly : OneSide == Keep ? global::SyncShark.Core.Contracts.OneSidePolicy.KeepEverything : global::SyncShark.Core.Contracts.OneSidePolicy.RespectDeletes;
    /// <summary>The engine's reason these two choices cannot be used together, shown in place of their effect; otherwise the effect.</summary>
    public string OneSideEffect => global::SyncShark.Core.Contracts.FirstSyncRange.Refusal(Differs.Rule, OneSidePolicy)
        ?? Text.DesktopText.Get(OneSide == Match ? Differs.Rule == FirstRunPolicy.LocalWins ? "MatchPcEffect" : "MatchDropboxEffect" : OneSide == Respect ? "RespectEffect" : "KeepEverythingEffect");
}
