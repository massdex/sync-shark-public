namespace SyncShark.Core.Contracts;

/// <summary>One local item as last read: kind, file identity, size, modified time and cloud attributes. A negative size marks an item that exists but could not be read.</summary>
public sealed record LocalFacts(bool IsFolder, long FileId, long Size, long MtimeTicks, FileAttributes Cloud = default)
{
    // winnt.h FILE_ATTRIBUTE_* bits not named by System.IO.FileAttributes.
    public const FileAttributes Pinned = (FileAttributes)0x00080000, Unpinned = (FileAttributes)0x00100000;
    private const FileAttributes ColdMask = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;
    public const FileAttributes Excluded = Pinned | Unpinned;
    public const FileAttributes CloudMask = Pinned | Unpinned | ColdMask | FileAttributes.ReparsePoint;
    private readonly FileAttributes cloud = Cloud & CloudMask;
    public FileAttributes Cloud { get => cloud; init => cloud = value & CloudMask; }
    public static bool IsOnlineOnlyAttributes(FileAttributes attributes) => (attributes & ColdMask) != 0;
    internal static bool IsPointer(LocalFacts? facts) => facts is { IsFolder: false, Size: >= 0 } && IsOnlineOnlyAttributes(facts.Cloud);

    internal static bool IsSkipped(string? notice) => SavedNotice.Read(notice).Reason == nameof(TextKey.FailSkipped);
    internal TextKey? SkipReason { get; init; }
    /// <summary>Records an existing item whose metadata could not be read. It keeps the number it was listed with, by which the journal reports its next change.</summary>
    public static LocalFacts Unread(bool isFolder, TextKey? reason = null, long listedId = 0) => new(isFolder, listedId, -1, 0) { SkipReason = reason };
}
