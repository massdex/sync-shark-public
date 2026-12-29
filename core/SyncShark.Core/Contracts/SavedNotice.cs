namespace SyncShark.Core.Contracts;

/// <summary>The text an item or a pair keeps for its notice: a reason, and for some reasons a tab and one detail. Databases hold this
/// form, so it does not change.</summary>
public static class SavedNotice
{
    private const char Separator = '\t';

    /// <summary>The text to save for this reason and its detail, or for the reason alone.</summary>
    public static string Of(string reason, string? detail) => detail == null ? reason : reason + Separator + detail;

    /// <summary>The reason and the detail of a saved text; the detail may hold further tabs and is null when there is none.</summary>
    public static (string? Reason, string? Detail) Read(string? saved)
    {
        var parts = saved?.Split(Separator, 2);
        return (parts?[0], parts?.ElementAtOrDefault(1));
    }

    /// <summary>The note of an unread Google Drive item that waits for a change there, or null. Several items of one name wait for a rename, under the
    /// path the item is stored with, read from item only then. What Drive cannot give has its reason in place of the revision.</summary>
    public static string? OfDrive<T>(RemoteFacts? remote, T item, Func<T, string> stored) => remote is not { Size: -1 } ? null
        : RelativePaths.IsRespelled(remote.Id) ? Of(nameof(TextKey.FailNameForbidden), stored(item))
        : remote.Rev == nameof(TextKey.FailDriveUnsupported) ? remote.Rev : null;

    /// <summary>The bin entry of the version this notice says was replaced, or null. It is the notice's detail and is never shown or logged.</summary>
    public static string? KeptEntry(string? saved) => NoticeKeys.ReplacedLocal(saved) ? Read(saved).Detail : null;
}
