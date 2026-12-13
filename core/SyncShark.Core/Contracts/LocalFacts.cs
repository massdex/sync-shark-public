namespace SyncShark.Core.Contracts;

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

    internal static bool IsSkipped(string? notice) => notice == nameof(TextKey.FailSkipped) || notice?.StartsWith(nameof(TextKey.FailSkipped) + "\t", StringComparison.Ordinal) == true;
    internal TextKey? SkipReason { get; init; }
    /// <summary>Records an existing item whose metadata could not be read.</summary>
    public static LocalFacts Unread(bool isFolder, TextKey? reason = null) => new(isFolder, 0, -1, 0) { SkipReason = reason };
}
