namespace SyncShark.Core.Contracts;

/// <summary>The device's local files as the engine reads and changes them. Item paths are relative to the pair root.
/// Every effect holds only while the facts its decision read still hold; otherwise it throws
/// <see cref="ChangedUnderneathException"/> and changes nothing. A full volume surfaces as <see cref="InsufficientSpaceException"/>.</summary>
public interface ILocalFiles
{
    /// <summary>Whether the device reported a full volume when writing a file.</summary>
    bool IsDiskFull(Exception error) => InsufficientSpaceException.IsDiskFull(error);

    /// <summary>Refuses a name this device cannot store, or a respelled path (<see cref="RelativePaths.IsRespelled"/>), with <see cref="ItemFailedException"/> (FailNameForbidden).</summary>
    void CheckName(string path);

    /// <summary>The stored form of a relative path this device reports, by this device's name rules; throws <see cref="ArgumentException"/>
    /// for a name they refuse. Every rule refuses an empty path, "." and ".." segments, and NUL; Windows keeps
    /// <see cref="PathNames.NormalizeRelative"/>, which also refuses U+0001 to U+001F and reads a backslash as a separator, and other devices
    /// refuse a backslash with <see cref="PathNames.NormalizeInventoryPath"/>.</summary>
    string LocalPath(string path);

    /// <summary>Resolve a missed composed folder for listing. Null is unproved; a result without facts proves absence.</summary>
    LocalSeen? ResolveFolder(PairDef pair, string path);

    /// <summary>The current facts of the item, or null when it is absent.</summary>
    LocalFacts? Read(PairDef pair, string path);

    /// <summary>Whether a complete read of the folder finds any entry. When <paramref name="unchanged"/> is given, the folder must still have those facts.</summary>
    bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null);

    /// <summary>Opens the file for upload or hashing while it matches <paramref name="expected"/>; the stream's end check refuses a later change.</summary>
    LocalReadStream Source(PairDef pair, string path, LocalFacts? expected);

    /// <summary>Returns the folder that matches <paramref name="expected"/>, or creates it, with its parents, when <paramref name="expected"/> is null and the name is free.</summary>
    LocalFacts Folder(PairDef pair, string path, LocalFacts? expected);

    /// <summary>Renames the item that matches <paramref name="expected"/> to a free name, or changes only its letter case.</summary>
    LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly);

    /// <summary>Moves the item that matches <paramref name="expected"/> into the bin. Throws <see cref="ItemFailedException"/> (RecycleFailed) and keeps
    /// the item when its bytes cannot be kept there; <paramref name="newHash"/> lets a refusal name the refused content. Returns the entry and actual leaf, or null for no payload.</summary>
    Task<(string Entry, string Path)?> Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null);

    /// <summary>Moves the folder that matches <paramref name="expected"/> into the bin only while it holds nothing. A folder that something has
    /// come into keeps its place and content, and <see cref="ChangedUnderneathException"/> is thrown.</summary>
    Task RecycleEmptied(PairDef pair, string path, LocalFacts expected, CancellationToken ct) =>
        HasEntries(pair, path, expected) ? throw new ChangedUnderneathException(path) : Recycle(pair, path, expected, ct);

    /// <summary>Whether the bin takes a folder apart, copying and removing one item after the other, because it lies in another storage. A folder with
    /// recorded files then goes item by item, so that each file goes only in its recorded version.</summary>
    bool TakesFoldersApart => false;

    /// <summary>Deletes for good the version with these facts and this content, which the bin refused. <paramref name="confirm"/> gets the deletion
    /// once the content is checked and runs it only while the user's confirmation still holds. Windows deletes through its held handle instead.</summary>
    Task DeleteVersionAsync(PairDef pair, string path, LocalFacts expected, string content, IContentHash hash, Func<Action, Task> confirm, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Installs a verified private copy, or returns null before installation if the copy is unusable. Installation errors propagate.
    /// Without a <paramref name="source"/> the copy is known by its entry alone and keeps its own time. Kept is the bin entry of the replaced file.</summary>
    Task<(LocalFacts Facts, string? Kept)?> TryRestore(PairDef pair, string path, RemoteFacts? source, LocalFacts? expected,
        (string Entry, string Path) copy, Func<IContentHash>? newHash, Func<Task<bool>> replacing, CancellationToken ct);

    /// <summary>Writes the verified body to a download stage, then installs it at the path: over the file that still matches
    /// <paramref name="expected"/> after recycling it, over a folder only when <paramref name="replacing"/> removed it, or into a free name.
    /// <paramref name="replacing"/> runs once the body is staged and the existing target is checked, just before it is removed; for a folder, false keeps it.
    /// An occupied or changed target keeps the target and discards the stage. Kept is the bin entry of the replaced file.</summary>
    Task<(LocalFacts Facts, string? Kept)> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null, Action<long>? progress = null);

    /// <summary>Makes room for this many bytes beside the pair's files by deleting the oldest entries of the bin there; false, with nothing deleted,
    /// when even the whole bin would not be enough. A device without online-only files makes room only in <see cref="Place"/>.</summary>
    bool MakeRoom(PairDef pair, long bytes, CancellationToken ct) => true;

    /// <summary>Checks a proposed root without opening it for identity verification.</summary>
    bool RootExists(string path);

    /// <summary>The local root's identity as stored in <see cref="RootIds"/>: its volume and the folder's file id, plus the drive type where available.</summary>
    (long Volume, string FileId, DriveType? Type) RootIdentity(string path);

    /// <summary>Trims expired entries and returns names of entries still present in accessible private bins.</summary>
    Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, int days, CancellationToken ct);

    /// <summary>Permanently removes the entries older than the one that reaches this many bytes, counted from the newest over all accessible private bins together,
    /// and returns the names it removed. That entry stays, so the newest always does.</summary>
    Task<IReadOnlySet<string>> LimitBinAsync(IEnumerable<string> pairRoots, long bytes, CancellationToken ct);

    /// <summary>Without a list, removes nothing and returns the complete entries each accessible private bin holds when it is read; that list is for the second call only. Given that list,
    /// permanently removes exactly those entries and returns the names it removed. Given the folder of a bin as well, reads and empties only that bin. Null if unsupported.</summary>
    Func<IEnumerable<string>, string?, IReadOnlySet<string>?, CancellationToken, Task<IReadOnlySet<string>>>? EmptyBin { get; }

    /// <summary>Gets the folder of a private bin with each size that goes into it, and with each that leaves it as a negative number.</summary>
    Action<string, long>? BinMoved { set { } }

    /// <summary>The folders of the private bins that are there now, the main one first, without reading what they hold. Each is also the name by which its bin is asked for and told here.</summary>
    Task<IReadOnlyList<string>> BinFoldersAsync(IEnumerable<string> pairRoots, CancellationToken ct);

    /// <summary>The folder of a private bin as the user finds it, to show and open only.</summary>
    string ShownBin(string folder) => folder;

    /// <summary>Logical bytes in the private bin with this folder, without removing anything.</summary>
    Task<long> BinSizeAsync(IEnumerable<string> pairRoots, string folder, CancellationToken ct);

    /// <summary>The items in the pair's folder that Dropbox's own app was told to ignore, the outermost one of each branch. A device without that app has none.</summary>
    Task<IReadOnlyList<string>> IgnoredByDropboxAsync(PairDef pair, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Whether this pair's download stage may be moved to the bin now because no writer can still be using it.</summary>
    bool MayMoveStage(PairDef pair, string path);
}
