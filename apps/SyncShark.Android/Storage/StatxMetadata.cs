using System.Runtime.InteropServices;
using Android.Systems;

namespace SyncShark.Android.Storage;

// Linux UAPI linux/stat.h: struct statx has a fixed ABI, including space for fields we do not use.
[StructLayout(LayoutKind.Explicit, Size = RecordLength)]
internal struct StatxMetadata
{
    private const int RecordLength = 0x100;
    [FieldOffset(0x00)] private uint mask;
    [FieldOffset(0x1c)] internal ushort Mode;
    [FieldOffset(0x20)] internal long Inode;
    [FieldOffset(0x28)] internal long Length;
    [FieldOffset(0x70)] internal long Modified;
    [FieldOffset(0x78)] internal uint ModifiedNanos;

    // linux/fcntl.h and linux/stat.h. A cached FUSE name can outlive the lower unlink that woke inotify.
    private const int CurrentDirectory = -100, NoFollow = 0x100, NoAutomount = 0x800, ForceSync = 0x2000;
    private const uint BasicStats = 0x7ff, Type = 0x01, InodeNumber = 0x100, FileLength = 0x200, ModificationTime = 0x40;

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int directory, string path, int flags, uint request, out StatxMetadata result);

    internal static bool TryRead(string path, out StatxMetadata stat)
    {
        if (statx(CurrentDirectory, path, NoFollow | NoAutomount | ForceSync, BasicStats, out stat) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == OsConstants.Enoent || error == OsConstants.Enotdir) return false;
            throw new ErrnoException(nameof(statx), error);
        }
        stat.Require(Type | InodeNumber);
        return true;
    }

    internal readonly void RequireFileData() => Require(FileLength | ModificationTime);

    private readonly void Require(uint fields)
    {
        if ((mask & fields) != fields) throw new ErrnoException(nameof(statx), OsConstants.Eio);
    }
}
