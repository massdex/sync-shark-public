using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The two first-sync choices one action carries (which side wins when files differ; what happens to one-sided items):
/// their order, engine defaults, wire values, words and effect. <c>device</c> is the client's word for its own side (PC, phone).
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
    public static string DiffersText(FirstRunPolicy rule, string device, ClientKey service = ClientKey.Dropbox) => rule switch {
        FirstRunPolicy.LocalWins => ClientText.Format(ClientKey.FirstSyncThisDevice, device), FirstRunPolicy.DropboxWins => ClientText.Get(ClientKey.FirstSyncDropbox, service), _ => ClientText.Get(ClientKey.FirstSyncNewest) };

    /// <summary>The wire value of a "when files differ" choice.</summary>
    public static string DiffersValue(FirstRunPolicy rule) => FolderStateChange.DiffersChoices.First(c => c.Policy == rule).Word;

    /// <summary>The words for a "files on one side" choice.</summary>
    public static string OneSideText(string oneSide) => ClientText.Get(oneSide switch {
        FolderStateChange.Keep => ClientKey.KeepEverything, FolderStateChange.Match => ClientKey.MatchExactly, _ => ClientKey.RespectDeletes });

    /// <summary>The engine's reason these choices cannot be used together, or null when they can.</summary>
    public static string? Refusal(FirstRunPolicy differs, string oneSide) => FirstSyncRange.Refusal(differs, FolderStateChange.Policy(FolderStateChange.OneSideChoices,oneSide));

    /// <summary>What a "when files differ" choice does, or null when its own words say it all.</summary>
    public static string? WinnerEffect(FirstRunPolicy rule, string device, ClientKey service = ClientKey.Dropbox) => rule switch {
        FirstRunPolicy.NewestWins => ClientText.Get(ClientKey.FirstSyncNewestEffect, service), FirstRunPolicy.LocalWins => ClientText.Format(ClientKey.FirstSyncDeviceEffect, device), _ => null };

    internal static string KeepEffect(string device, ClientKey service) => service == ClientKey.GoogleDrive
        ? ClientText.Format(ClientKey.DriveKeepEverything, device) : ClientText.Get(ClientKey.KeepEverythingEffect);

    /// <summary>The engine's reason these two choices cannot be used together, otherwise their effect: how Newest wins decides, then what happens to files on one side.
    /// <paramref name="rejoin"/> is for a folder that syncs again, where a file deleted on either side takes the other copy with it;
    /// without <paramref name="newest"/> the client shows <see cref="WinnerEffect"/> beside the first choice.</summary>
    public static string Effect(FirstRunPolicy differs, string oneSide, string device, bool rejoin = false, bool newest = true, ClientKey service = ClientKey.Dropbox)
    {
        if (Refusal(differs, oneSide) is { } refusal) return service == ClientKey.GoogleDrive ? ClientText.Get(ClientKey.FirstSyncChooseSide) : refusal;
        string effect;
        if (oneSide == FolderStateChange.Match) {
            var key = differs != FirstRunPolicy.LocalWins ? ClientKey.MatchDropboxEffect
                : service == ClientKey.GoogleDrive ? ClientKey.DriveMatchDevice : ClientKey.MatchDeviceEffect;
            effect = string.Format(ClientText.Get(key, service), device);
        } else {
            var kept = oneSide != FolderStateChange.Respect ? KeepEffect(device, service)
                : rejoin ? ClientText.Get(ClientKey.RejoinDeleted) : ClientText.Format(ClientKey.RespectEffect, device);
            effect = newest && differs == FirstRunPolicy.NewestWins ? string.Join(' ', WinnerEffect(differs, device, service), kept) : kept;
        }
        return rejoin ? string.Join(' ', effect, ClientText.Get(ClientKey.RejoinLeaveAlone)) : effect;
    }
}
