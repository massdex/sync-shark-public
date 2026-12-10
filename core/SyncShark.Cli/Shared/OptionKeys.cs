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
    public const string Account = nameof(Account);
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
    public const string Version = nameof(Version);
    public const string Keep = nameof(Keep);
    public const string Differs = nameof(Differs);
    public const string OneSide = nameof(OneSide);

    // A removal choice is not confirmation to reset a pair's baseline.
    internal static bool AcceptsChoice(CliInvocation cmd) => cmd.Value(Choice) is not { } choice || cmd.CommandKey switch
    {
        CommandKeys.PairsRoot => choice is KeepValue or FirstSyncValue,
        CommandKeys.PairsRemove => choice is CancelValue or DownloadValue or NowValue,
        CommandKeys.PairsExplorerIcon => choice is SyncSharkValue or DropboxValue,
        CommandKeys.PairsNewFiles => choice is OnlineOnlyValue or DownloadValue,
        _ => false
    };
}
