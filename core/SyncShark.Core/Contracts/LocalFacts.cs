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

    internal static LocalFacts Unread(bool isFolder) => new(isFolder, 0, -1, 0);
}
