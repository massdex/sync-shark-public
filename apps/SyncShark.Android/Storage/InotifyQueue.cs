using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Android.Systems;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Android.Storage;

/// <summary>The native queue, watches and wake descriptor for one observed pair.</summary>
internal sealed class InotifyQueue : IDisposable
{
    // linux/inotify.h event and option bits.
    private const uint Modify = 0x2, Attributes = 0x4, CloseWrite = 0x8, MovedFrom = 0x40, MovedTo = 0x80, Create = 0x100, Delete = 0x200;
    private const uint DeleteSelf = 0x400, MoveSelf = 0x800, Unmount = 0x2000, Overflow = 0x4000, Ignored = 0x8000, DirectoryEvent = 0x40000000;
    private const uint OnlyDirectory = 0x01000000, NoFollow = 0x02000000;
    private const uint Arrived = MovedTo | Create;
    private const uint FileChanges = Modify | Attributes | CloseWrite | MovedFrom | Arrived | Delete;
    internal const uint SelfChanges = DeleteSelf | MoveSelf;
    private const uint WatchMask = FileChanges | SelfChanges | OnlyDirectory | NoFollow;
    // Android bionic fcntl.h: O_NONBLOCK and O_CLOEXEC. read() on an empty nonblocking queue returns EAGAIN.
    private const int Nonblocking = 0x800, CloseOnExec = 0x80000, Again = 11, Interrupted = 4;
    [DllImport("libc", SetLastError = true)] private static extern int inotify_init1(int flags);
    [DllImport("libc", SetLastError = true)] private static extern int inotify_add_watch(SafeFileHandle fd, string path, uint mask);
    [DllImport("libc", SetLastError = true)] private static extern nint read(SafeFileHandle fd, byte[] buffer, nuint count);

    private readonly SafeFileHandle fd;
    private readonly SafeFileHandle wake;
    private readonly byte[] buffer;
    private readonly Dictionary<int, string> folders;
    private readonly string root;
    // One unresolved directory departure per queue; independent descriptors remain usable.
    private (uint Cookie, string Path)? departure;
    private int? movedWatch;
    /// <summary>The full temporary and final path of the capitals-only rename that the app is making of a folder in this queue; null when it makes none.</summary>
    internal (string Hop, string Final)? OwnRename { get; set; }

    internal InotifyQueue(string root, int bufferSize)
    {
        this.root = root;
        int raw = inotify_init1(Nonblocking | CloseOnExec);
        if (raw < 0) throw new IOException(root, new Win32Exception(Marshal.GetLastPInvokeError()));
        fd = Descriptor(raw);
        try
        {
            wake = Descriptor(eventfd(0, Nonblocking | CloseOnExec));
            buffer = new byte[bufferSize];
            folders = [];
        }
        catch { fd.Dispose(); throw; }
    }

    private static SafeFileHandle Descriptor(int fd) => fd < 0 ? throw new Win32Exception(Marshal.GetLastPInvokeError()) : new((IntPtr)fd, true);
    [DllImport("libc", SetLastError = true)] private static extern int eventfd(uint initial, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int eventfd_write(SafeFileHandle fd, ulong value);
    [DllImport("libc", SetLastError = true)] private static extern int eventfd_read(SafeFileHandle fd, out ulong value);

    internal void Wake()
    {
        while (eventfd_write(wake, 1) < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == Again) return; // Already readable.
            if (error != Interrupted) throw new Win32Exception(error);
        }
    }

    /// <summary>Watches one folder; false when its descriptor still carries another name. Any folder below the root can be refused alone,
    /// at the system's limit of watches too: <paramref name="refused"/> then says why and every other watch stands.</summary>
    internal bool Watch(string folder, out int wd, out Win32Exception? refused)
    {
        refused = null;
        wd = inotify_add_watch(fd, Path.Combine(root, folder), WatchMask);
        if (wd >= 0) return folders.TryAdd(wd, folder) || Maps(wd, folder);
        var error = Marshal.GetLastPInvokeError();
        // inotify_add_watch(2): EBADF and EINVAL name the queue, not the folder. ENOSPC is the limit of watches, not a full disk.
        if (folder.Length == 0 || error == OsConstants.Ebadf || error == OsConstants.Einval)
            throw new IOException(error == OsConstants.Enospc ? Text.Get(TextKey.RootLocalNoWatchLeft) : folder, new Win32Exception(error));
        if (error != OsConstants.Enoent) refused = new(error); // Already removed otherwise; its parent remains watched.
        return true;
    }

    // New capitals do not make a watched folder another folder: a listing can still have the spelling from before a rename.
    internal bool Maps(int wd, string folder) => folders.TryGetValue(wd, out var path) && (path == folder || PathNames.Same(path, folder));

    internal bool AwaitingDestination => departure.HasValue;

    internal bool Read(out Span<byte> bytes)
    {
        bytes = default;
        while (true)
        {
            int count = (int)read(fd, buffer, (nuint)buffer.Length);
            if (count < 0 && Marshal.GetLastPInvokeError() == Interrupted) continue;
            if (count < 0 && Marshal.GetLastPInvokeError() == Again) return true;
            if (count <= 0) return false;
            bytes = buffer.AsSpan(..count);
            return true;
        }
    }

    internal string? Decode(ref Span<byte> bytes, out string folder, out string? leaf, out bool? isFolder, out bool arrival, out bool left)
    {
        leaf = null;
        (isFolder, arrival, left) = (null, false, false);
        folder = string.Empty;
        // struct inotify_event: int wd; uint32_t mask, cookie, len; char name[len].
        const int word = sizeof(uint), header = 4 * word;
        int wd = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes[word..]);
        uint cookie = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(2 * word)..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes[(3 * word)..]);
        var name = bytes.Slice(header, length);
        bytes = bytes[(header + length)..];
        if ((mask & (Overflow | Unmount)) != 0) return (mask & Overflow) != 0 ? nameof(Overflow) : nameof(Unmount);
        if ((mask & SelfChanges) != 0 && Maps(wd, string.Empty)) return nameof(SelfChanges);
        if ((mask & MoveSelf) != 0)
        {
            if ((mask & ~DirectoryEvent) != MoveSelf || movedWatch != wd)
                return nameof(MoveSelf);
            movedWatch = null;
            return null;
        }
        if (!folders.TryGetValue(wd, out folder!)) return (mask & Ignored) != 0 ? null : nameof(wd);
        if (departure is { } from && PathNames.IsSelfOrUnderKey(folder, from.Path)) return nameof(departure);
        if ((mask & SelfChanges) != 0) { folders.Remove(wd); return null; }
        if ((mask & Ignored) != 0) return nameof(Ignored);
        if (!name.IsEmpty)
        {
            leaf = Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]);
            // inotify(7): a deleted file that is still open is reported under the name it had. So only its arrival says that a file has the name.
            isFolder = (mask & DirectoryEvent) != 0 ? true : (mask & Arrived) != 0 ? false : null;
            arrival = isFolder == true && (mask & Arrived) != 0;
            left = (mask & MovedFrom) != 0;
            if (isFolder == true) return MapMove(mask, cookie, folder, leaf) ? null : nameof(MapMove);
        }
        return null;
    }

    private bool MapMove(uint mask, uint cookie, string parent, string leaf)
    {
        if ((mask & (MovedFrom | MovedTo)) == 0) return true;
        var path = PathNames.Child(parent, leaf);
        if ((mask & MovedFrom) != 0)
        {
            if (!folders.ContainsValue(path)) return true; // No existing watch to relocate.
            if (AwaitingDestination || movedWatch.HasValue) return false;
            departure = (cookie, path);
            return cookie != 0;
        }
        if (departure is not { } from || from.Cookie != cookie) return true; // Independent arrival; its path will be walked.
        departure = null;
        if (StageNames.IsStage(leaf) || folders.ContainsValue(path)) return false;
        // On this fd the kernel returns the existing descriptor only for the same directory inode.
        int wd = inotify_add_watch(fd, Path.Combine(root, path), WatchMask);
        // The app's own rename can have left its temporary name before this is read. The check below takes the final name only for the same folder.
        if (wd < 0 && OwnRename is { } own && PathNames.Same(Path.Combine(root, path), own.Hop)) wd = inotify_add_watch(fd, own.Final, WatchMask);
        if (!Maps(wd, from.Path)) return false;
        foreach (var (key, value) in folders)
            if (PathNames.IsSelfOrUnderKey(value, from.Path))
            {
                if (value.Length == from.Path.Length && key != wd) return false;
                folders[key] = path + value[from.Path.Length..];
            }
        movedWatch = wd;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PollFd(SafeHandle handle)
    {
        private int fd = handle.DangerousGetHandle().ToInt32();
        private const short Readable = 1; // poll.h POLLIN
        private short events = Readable;
        internal short Revents = 0;
    }
    [DllImport("libc", SetLastError = true)] private static extern int poll([In, Out] PollFd[] fds, nuint count, int timeout);

    internal PollFd[] PollDescriptors() => [new(fd), new(wake)];

    internal void Wait(PollFd[] fds)
    {
        while (poll(fds, (nuint)fds.Length, -1) < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != Interrupted) throw new Win32Exception(error);
        }
        if (fds[1].Revents != 0) _ = eventfd_read(wake, out _);
    }

    public void Dispose() { fd.Dispose(); wake.Dispose(); }
}
