namespace SyncShark.Core.Contracts;

/// <summary>The device's local files as the engine reads and changes them. Item paths are relative to the pair root.
/// Every effect holds only while the facts its decision read still hold; otherwise it throws
/// <see cref="ChangedUnderneathException"/> and changes nothing. A full volume surfaces as <see cref="InsufficientSpaceException"/>.</summary>
public interface ILocalFiles
{
    /// <summary>Refuses a name this device cannot store with <see cref="ItemFailedException"/> (FailNameForbidden).</summary>
    void CheckName(string path);

    /// <summary>The stored form of a relative path this device reports, by this device's name rules; throws <see cref="ArgumentException"/>
    /// for a name they refuse. Every rule refuses an empty path, "." and ".." segments, and characters U+0000 to U+001F; Windows keeps
    /// <see cref="PathNames.NormalizeRelative"/>, which reads a backslash as a separator, and other devices refuse it with
    /// <see cref="PathNames.NormalizeInventoryPath"/>.</summary>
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

    /// <summary>Installs a verified private copy, or returns null before installation if the copy is unusable. Installation errors propagate.</summary>
    Task<LocalFacts?> TryRestore(PairDef pair, string path, RemoteFacts source, LocalFacts? expected,
        (string Entry, string Path) copy, Func<IContentHash> newHash, Func<Task<bool>> replacing, CancellationToken ct);

    /// <summary>Writes the verified body to a download stage, then installs it at the path: over the file that still matches
    /// <paramref name="expected"/> after recycling it, over a folder only when <paramref name="replacing"/> removed it, or into a free name.
    /// <paramref name="replacing"/> runs once the body is staged and the existing target is checked, just before it is removed; for a folder, false keeps it.
    /// An occupied or changed target keeps the target and discards the stage.</summary>
    Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body,
        IContentHash hash, Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null);

    /// <summary>Checks a proposed root without opening it for identity verification.</summary>
    bool RootExists(string path);

    /// <summary>Reads the old Desktop choice, or returns null when there is no file to import.</summary>
    Task<string?> ReadDesktopFixNamesAsync(string file, CancellationToken ct);

    /// <summary>Removes the old Desktop choice after the host has saved it durably.</summary>
    void DeleteDesktopFixNames(string file);

    /// <summary>The local root's identity as stored in <see cref="RootIds"/>: its volume and the folder's file id, plus the drive type where available.</summary>
    (long Volume, string FileId, DriveType? Type) RootIdentity(string path);

    /// <summary>Trims expired entries and returns names of entries still present in accessible private bins.</summary>
    Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct);

    /// <summary>Permanently empties accessible private bins and returns names of entries still present; null if unsupported.</summary>
    Func<IEnumerable<string>, CancellationToken, Task<IReadOnlySet<string>>>? EmptyBin => null;

    /// <summary>Logical bytes in accessible private bins, without removing anything.</summary>
    Task<long> BinSizeAsync(IEnumerable<string> pairRoots, CancellationToken ct);

    /// <summary>Whether this pair's download stage may be moved to the bin now because no writer can still be using it.
    /// The default answers no and leaves every stage in place.</summary>
    bool MayMoveStage(PairDef pair, string path) => false;
}
