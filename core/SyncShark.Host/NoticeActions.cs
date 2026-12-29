using System.Collections.Frozen;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.Api.NoticeOffer;

namespace SyncShark.Host;

/// <summary>The one place that says which actions each notice reason offers, in display order.</summary>
internal static class NoticeActions
{
    private static readonly string[] Default = [Retry, Ignore], IgnoreOnly = [Ignore], RetryExclude = [Retry, Exclude, Ignore], ExcludeOnly = [Exclude, Ignore];
    // No Retry where the note waits for the item's own next observation or the decision gives the same answer on the same state;
    // derived issues have no stored error to Ignore. Mute applies to the item, not the issue.
    private static readonly FrozenDictionary<string, string[]> Table = new Dictionary<string, string[]>
    {
        [nameof(TextKey.FailNameForbidden)] = OperatingSystem.IsAndroid() ? [NoticeOffer.Rename, KeepDropboxOnly, Ignore] : [NoticeOffer.Rename, Swap, KeepDropboxOnly, Ignore], [nameof(TextKey.FailSkipped)] = ExcludeOnly,
        [nameof(TextKey.FailLocalUnreadable)] = RetryExclude, [nameof(TextKey.FailRemoteUnreadable)] = RetryExclude,
        [nameof(TextKey.FailLocalInUse)] = RetryExclude, [nameof(TextKey.FailLocalInUseOrAccessDenied)] = RetryExclude, [nameof(TextKey.FailLocalNoSpace)] = RetryExclude,
        [nameof(TextKey.RecycleFailed)] = RetryExclude, [nameof(TextKey.RecycleUnavailable)] = RetryExclude, [nameof(TextKey.FailKindDiffers)] = RetryExclude,
        [nameof(TextKey.InfoFolderKept)] = IgnoreOnly, [nameof(TextKey.InfoHistoryUnread)] = IgnoreOnly, [nameof(TextKey.FailBothCopiesKept)] = ExcludeOnly,
        [nameof(TextKey.InfoNewestPcWon)] = IgnoreOnly, [nameof(TextKey.InfoNewestRemoteWon)] = IgnoreOnly, [nameof(TextKey.InfoTiePcWon)] = IgnoreOnly,
        [nameof(TextKey.InfoCapitalsDiffer)] = IgnoreOnly,
        [nameof(TextKey.InfoTieRemoteWon)] = IgnoreOnly, [nameof(TextKey.InfoMovedTwice)] = IgnoreOnly, [nameof(TextKey.InfoMoveDeleted)] = IgnoreOnly, [nameof(TextKey.InfoMoveEdited)] = IgnoreOnly,
        [nameof(TextKey.InfoFolderMovedEdited)] = IgnoreOnly,
        [nameof(TextKey.FailRemovalLeftItems)] = IgnoreOnly, [nameof(TextKey.FailDriveUnsupported)] = IgnoreOnly, [nameof(TextKey.FailDriveReadOnly)] = IgnoreOnly,
        [nameof(TextKey.DownloadIncomplete)] = RetryExclude, [nameof(TextKey.DownloadHashMismatch)] = RetryExclude, [nameof(TextKey.DownloadRevisionMismatch)] = RetryExclude,
        [nameof(TextKey.DropboxRefused)] = RetryExclude, [nameof(TextKey.ClashNameTaken)] = RetryExclude,
        [nameof(TextKey.FailDropboxTooManyFiles)] = ExcludeOnly, [nameof(TextKey.FailDropboxNoPermission)] = RetryExclude, [nameof(TextKey.FailDropboxNoSpace)] = RetryExclude,
        [nameof(TextKey.FailDropboxNameRejected)] = ExcludeOnly,
        [nameof(TextKey.InfoAppearedOnPc)] = [SyncAgain, KeepNotSynced], [nameof(TextKey.InfoAppearedInDropbox)] = [SyncAgain, KeepNotSynced]
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>A hidden notice offers Restore only; a bound refused version, which only an item row carries, adds Permanently delete, and a
    /// kept version, which only an item row names, adds its use. Items that share one name wait for a rename in Google Drive.</summary>
    internal static string[] For(string reason, bool hidden, string? version, bool kept = false, bool item = false, bool shared = false) {
        if (Eligible(Restore, hidden, version)) return [Restore];
        if (reason == nameof(TextKey.FailChooseVersion)) return item ? [ChooseDevice, ChooseDropbox, Ignore] : [Ignore];
        var actions = shared ? IgnoreOnly : Table.GetValueOrDefault(reason, Default);
        if (kept) actions = [NoticeOffer.UseThisVersion, .. actions];
        return Eligible(NoticeOffer.DeleteRefusedVersion, hidden, version) ? [.. actions, NoticeOffer.DeleteRefusedVersion] : [.. actions];
    }

    /// <summary>Whether a reason is derived from the rules and the records rather than stored on the row.</summary>
    internal static bool Derived(string reason) => reason is nameof(TextKey.InfoAppearedOnPc) or nameof(TextKey.InfoAppearedInDropbox);
}
