namespace SyncShark.Core.LocalFeed;

/// <summary>One physical NTFS record with the full file and historical parent references.</summary>
public sealed record UsnRecord(ulong FileId, ulong ParentId, ulong Usn, uint Reason, FileAttributes Attributes, string? Name)
{
    // winioctl.h USN_REASON_DATA_*, FILE_CREATE, FILE_DELETE, RENAME_*, HARD_LINK_CHANGE, REPARSE_POINT_CHANGE, CLOSE.
    internal const uint Content=7, Create=0x100, Delete=0x200, Old=0x1000, New=0x2000, Links=0x10000, Reparse=0x100000, Close=0x80000000;
}
