namespace SyncShark.Core.Contracts;

/// <summary>What a recorded notice tells the user, decided by its key and never by how the key is spelled.</summary>
public static class NoticeKeys
{
    /// <summary>Whether the notice only informs; its item did not fail.</summary>
    public static bool Informs(string notice) => Key(notice) is
        TextKey.InfoMovedTwice or TextKey.InfoCapitalsDiffer or TextKey.InfoFolderKept or TextKey.InfoMoveEdited or TextKey.InfoFolderMovedEdited
        or TextKey.InfoNewestPcWon or TextKey.InfoNewestRemoteWon or TextKey.InfoTiePcWon or TextKey.InfoMoveDeleted
        or TextKey.InfoTieRemoteWon or TextKey.InfoAppearedOnPc or TextKey.InfoAppearedInDropbox
        or TextKey.InfoHistoryUnread;

    /// <summary>Whether the notice says that its item did not sync.</summary>
    public static bool NotSynced(string notice) => Key(notice) is
        TextKey.FailChanged or TextKey.FailDropboxOutcomeUnknown
        or TextKey.FailDropboxNameRejected or TextKey.FailDropboxNoPermission or TextKey.FailDropboxNoSpace
        or TextKey.FailDropboxTooManyFiles or TextKey.FailLocalNoSpace or TextKey.FailLocalInUse
        or TextKey.FailLocalInUseOrAccessDenied or TextKey.FailDriveRestored or TextKey.FailKindDiffers
        or TextKey.FailLocalUnreadable or TextKey.FailRemoteUnreadable or TextKey.FailRootChanged or TextKey.FailRootUnbound
        or TextKey.FailSkipped or TextKey.FailNameForbidden or TextKey.FailNameForbiddenRenamed or TextKey.FailRemovalLeftItems
        or TextKey.FailBothCopiesKept or TextKey.FailChooseVersion
        or TextKey.FailDriveUnsupported or TextKey.FailDriveReadOnly;

    /// <summary>Whether the notice says that Dropbox's version took the place of this device's, which went to the bin.</summary>
    public static bool ReplacedLocal(string? notice) => notice != null && Key(notice) is TextKey.InfoNewestRemoteWon or TextKey.InfoTieRemoteWon;

    private static TextKey? Key(string notice) =>
        EnumNames.TryExact<TextKey>(SavedNotice.Read(notice).Reason, out var key) ? key : null;
}
