using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The two first-sync choices one action carries (which side wins when files differ; what happens to one-sided items):
/// their order, engine defaults, wire values, words and effect. <c>device</c> is the client's word for its own side (PC, phone)
/// and <c>bin</c> the word for where it puts removed local files.
/// </summary>
public static class FirstSyncChoice
{
    private static readonly EngineSettings Defaults = SettingsParser.Load();

    /// <summary>The "when files differ" choices in display order.</summary>
    public static IReadOnlyList<FirstRunPolicy> Differs { get; } = FolderStateChange.DiffersChoices.Select(c => c.Policy).ToArray();

    /// <summary>The "files on one side" choices in display order, as wire values.</summary>
    public static IReadOnlyList<string> OneSide { get; } = FolderStateChange.OneSideChoices.Select(c => c.Word).ToArray();

    /// <summary>The engine's default "when files differ" choice.</summary>
    public static FirstRunPolicy DefaultDiffers => Defaults.DefaultFirstRunPolicy;

    /// <summary>The engine's default "files on one side" choice, as a wire value.</summary>
    public static string DefaultOneSide => FolderStateChange.OneSideChoices.First(c => c.Policy == Defaults.DefaultOneSidePolicy).Word;

    /// <summary>The words for a "when files differ" choice.</summary>
    public static string DiffersText(FirstRunPolicy rule, string device) => rule switch {
        FirstRunPolicy.LocalWins => ClientText.Format(ClientKey.FirstSyncThisPc, device), FirstRunPolicy.DropboxWins => ClientText.Get(ClientKey.FirstSyncDropbox), _ => ClientText.Get(ClientKey.FirstSyncNewest) };

    /// <summary>The wire value of a "when files differ" choice.</summary>
    public static string DiffersValue(FirstRunPolicy rule) => FolderStateChange.DiffersChoices.First(c => c.Policy == rule).Word;

    /// <summary>The words for a "files on one side" choice.</summary>
    public static string OneSideText(string oneSide) => ClientText.Get(oneSide switch {
        FolderStateChange.Keep => ClientKey.KeepEverything, FolderStateChange.Match => ClientKey.MatchExactly, _ => ClientKey.RespectDeletes });

    /// <summary>The engine's reason these two choices cannot be used together, otherwise the effect of the "files on one side" choice.</summary>
    /// <summary>The engine's reason these choices cannot be used together, or null when they can.</summary>
    public static string? Refusal(FirstRunPolicy differs, string oneSide) => FirstSyncRange.Refusal(differs, FolderStateChange.Policy(FolderStateChange.OneSideChoices,oneSide));

    public static string Effect(FirstRunPolicy differs, string oneSide, string device, string bin) =>
        Refusal(differs, oneSide) ?? (oneSide == FolderStateChange.Match
            ? differs == FirstRunPolicy.LocalWins ? ClientText.Format(ClientKey.MatchPcEffect, device) : ClientText.Format(ClientKey.MatchDropboxEffect, device, bin)
            : ClientText.Get(oneSide == FolderStateChange.Respect ? ClientKey.RespectEffect : ClientKey.KeepEverythingEffect));
}
