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
    [FieldOffset(0x88)] private uint major;
    [FieldOffset(0x8c)] private uint minor;

    // Bionic sys/sysmacros.h makedev: preserve the st_dev value already stored in pair bindings.
    internal readonly long Device => (long)(((major & 0xfffff000UL) << 32) | ((major & 0xfffUL) << 8) |
        ((minor & 0xffffff00UL) << 12) | (minor & 0xffUL));

    // linux/fcntl.h and linux/stat.h. A cached FUSE name can outlive the lower unlink that woke inotify.
    private const int CurrentDirectory = -100, NoFollow = 0x100, NoAutomount = 0x800, ForceSync = 0x2000;
    private const uint BasicStats = 0x7ff, Type = 0x01, InodeNumber = 0x100, FileLength = 0x200, ModificationTime = 0x40;

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int directory, string path, int flags, uint request, out StatxMetadata result);

    internal static StatxMetadata Read(string path)
    {
        if (statx(CurrentDirectory, path, NoFollow | NoAutomount | ForceSync, BasicStats, out var stat) != 0)
            throw new ErrnoException(nameof(statx), Marshal.GetLastPInvokeError());
        stat.Require(Type | InodeNumber);
        return stat;
    }

    internal readonly void RequireFileData() => Require(FileLength | ModificationTime);

    private readonly void Require(uint fields)
    {
        if ((mask & fields) != fields) throw new ErrnoException(nameof(statx), OsConstants.Eio);
    }
}
