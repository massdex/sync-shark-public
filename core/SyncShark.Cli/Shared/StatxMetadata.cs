#if !WINDOWS
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Cli.Shared;

/// <summary>One item's identity, size and times as the Linux kernel reports them.</summary>
// Linux UAPI linux/stat.h: struct statx has a fixed ABI, including space for fields we do not use.
[StructLayout(LayoutKind.Explicit, Size = RecordLength)]
public struct StatxMetadata
{
    private const int RecordLength = 0x100;
    [FieldOffset(0x00)] private uint mask;
    /// <summary>Hard links to the file.</summary>
    [FieldOffset(0x10)] public uint Links;
    /// <summary>File type and permission bits.</summary>
    [FieldOffset(0x1c)] public ushort Mode;
    /// <summary>The item's number on its device.</summary>
    [FieldOffset(0x20)] public long Inode;
    /// <summary>Size in bytes.</summary>
    [FieldOffset(0x28)] public long Length;
    /// <summary>Last change of content or metadata, in whole seconds since the Unix epoch.</summary>
    [FieldOffset(0x60)] public long Changed;
    /// <summary>Nanoseconds past <see cref="Changed"/>.</summary>
    [FieldOffset(0x68)] public uint ChangedNanos;
    /// <summary>Last write, in whole seconds since the Unix epoch.</summary>
    [FieldOffset(0x70)] public long Modified;
    /// <summary>Nanoseconds past <see cref="Modified"/>.</summary>
    [FieldOffset(0x78)] public uint ModifiedNanos;
    [FieldOffset(0x88)] private uint deviceMajor;
    [FieldOffset(0x8c)] private uint deviceMinor;

    // linux/fcntl.h and linux/stat.h. A cached FUSE name can outlive the lower unlink that woke inotify.
    private const int CurrentDirectory = -100, NoFollow = 0x100, NoAutomount = 0x800, EmptyPath = 0x1000, ForceSync = 0x2000;
    private const uint BasicStats = 0x7ff, Type = 0x01, InodeNumber = 0x100, FileLength = 0x200, ModificationTime = 0x40, ChangeTime = 0x80;

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int directory, string path, int flags, uint request, out StatxMetadata result);
    [DllImport("libc", SetLastError = true)]
    private static extern int statx(SafeFileHandle file, string empty, int flags, uint request, out StatxMetadata result);

    /// <summary>Reads the entry itself, not a link's target. Returns zero or the errno; each caller owns its exception.</summary>
    public static int Read(string path, out StatxMetadata stat) =>
        statx(CurrentDirectory, path, NoFollow | NoAutomount | ForceSync, BasicStats, out stat) == 0 ? 0 : Marshal.GetLastPInvokeError();

    /// <summary>Reads an open file, also after its name is gone. Returns zero or the errno.</summary>
    public static int Read(SafeFileHandle file, out StatxMetadata stat) =>
        statx(file, string.Empty, EmptyPath | NoAutomount | ForceSync, BasicStats, out stat) == 0 ? 0 : Marshal.GetLastPInvokeError();

    /// <summary>The device that holds the item.</summary>
    public readonly long Device => (long)deviceMajor << 32 | deviceMinor;

    /// <summary>Whether the file system supplied the type and inode.</summary>
    public readonly bool HasIdentity => Has(Type | InodeNumber);

    /// <summary>Whether the file system supplied the size and write time.</summary>
    public readonly bool HasFileData => Has(FileLength | ModificationTime);

    /// <summary>Whether the file system supplied everything that tells two versions of a file apart.</summary>
    public readonly bool HasVersion => Has(InodeNumber | FileLength | ModificationTime | ChangeTime);

    private readonly bool Has(uint fields) => (mask & fields) == fields;
}
#endif
