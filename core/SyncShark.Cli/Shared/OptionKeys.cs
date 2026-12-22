namespace SyncShark.Cli.Shared;

/// <summary>Stable keys in the embedded CLI catalog.</summary>
public static class OptionKeys
{
    public const string PcValue = "pc";
    public const string DropboxValue = "dropbox";
    public const string NewestValue = "newest";
    public const string KeepValue = "keep";
    public const string FirstSyncValue = "first-sync";
    public const string CancelValue = "cancel";
    public const string DownloadValue = "download";
    public const string NowValue = "now";
    public const string SyncSharkValue = "sync-shark";
    public const string OnlineOnlyValue = "online-only";
    public const string LocalValue = "local";
    /// <summary>Catalog name of the Dropbox route.</summary>
    public const string Route = nameof(Route);
    /// <summary>JSON argument or an absolute file prefixed with @.</summary>
    public const string Body = nameof(Body);
    /// <summary>Upload source file.</summary>
    public const string In = nameof(In);
    /// <summary>Non-replacing export destination.</summary>
    public const string Out = nameof(Out);
    public const string Account = nameof(Account);
    /// <summary>Whole days to retain recovery entries.</summary>
    public const string Days = nameof(Days);
    public const string Choice = nameof(Choice);
    public const string FirstSync = nameof(FirstSync);
    public const string Local = nameof(Local);
    public const string Name = nameof(Name);
    public const string Pair = nameof(Pair);
    public const string Path = nameof(Path);
    public const string Rel = nameof(Rel);
    public const string Rules = nameof(Rules);
    public const string Run = nameof(Run);
    public const string ShowFiles = nameof(ShowFiles);
    public const string Letter=nameof(Letter), Title=nameof(Title);
    public const string ItemId = nameof(ItemId);
    public const string ParentId = nameof(ParentId);
    public const string ParentPath = nameof(ParentPath);
    public const string CopyFile = nameof(CopyFile);
    public const string Version = nameof(Version);
    public const string Keep = nameof(Keep);
    public const string Differs = nameof(Differs);
    public const string OneSide = nameof(OneSide);
    public const string For = nameof(For);
    public const string Character = nameof(Character);
    public const string Search = nameof(Search);
    public const string Swap = nameof(Swap);
    public const string Confirm = nameof(Confirm);

    internal static T? Appearance<T>(string choice) where T : struct, Enum =>
        Enum.TryParse<T>(choice.Replace("-", ""), true, out var value) && Enum.IsDefined(value) ? value : null;

    // A removal choice is not confirmation to reset a pair's baseline. A pause length is one of the choices every client offers. A character
    // names one part Windows refuses, so a wrong one is refused rather than read as a wider group.
    internal static bool AcceptsChoice(CliInvocation cmd) => (cmd.Value(For) is not { } length || length is Api.PauseChoice.HalfHour or Api.PauseChoice.Tomorrow) &&
        (cmd.Value(Character) is not { } part || SyncShark.Core.Contracts.PathNames.IsWindowsPart(part)) &&
        (cmd.Value(Choice) is not { } choice || cmd.CommandKey switch
    {
        CommandKeys.PairsRoot => choice is KeepValue or FirstSyncValue,
        CommandKeys.PairsRemove => choice is CancelValue or DownloadValue or NowValue,
        CommandKeys.PairsExplorerIcon => choice is SyncSharkValue or DropboxValue,
        CommandKeys.PairsNewFiles => choice is OnlineOnlyValue or DownloadValue,
        CommandKeys.PairsFixNames => choice is Api.PairUpdate.AsApp or Api.PairUpdate.On or Api.PairUpdate.Off,
        CommandKeys.SettingsTheme => Appearance<SyncShark.Core.Contracts.ThemeMode>(choice) != null,
        CommandKeys.SettingsStatusIcons => Appearance<SyncShark.Core.Contracts.StatusIconStyle>(choice) != null,
        CommandKeys.SettingsFixNames => choice is Api.PairUpdate.On or Api.PairUpdate.Off,
        _ => false
    });
}
