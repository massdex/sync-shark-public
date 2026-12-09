#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Android.Storage;

/// <summary>The native queue, watches and wake descriptor for one observed pair.</summary>
internal sealed class InotifyQueue : IDisposable
{
    // linux/inotify.h: file data, attribute, close-write, rename, create, delete and watch lifetime events.
    private const uint FileChanges = 0x2 | 0x4 | 0x8 | 0x40 | 0x80 | 0x100 | 0x200;
    private const uint SelfChanges = 0x400 | 0x800, Unmount = 0x2000, Overflow = 0x4000, Ignored = 0x8000, DirectoryEvent = 0x40000000;
    private const uint Arrived = 0x80 | 0x100, MoveSelf = 0x800;
    // Android bionic fcntl.h: O_NONBLOCK and O_CLOEXEC. read() on an empty nonblocking queue returns EAGAIN.
    private const int Nonblocking = 0x800, CloseOnExec = 0x80000, Again = 11, Interrupted = 4;
    [DllImport("libc", SetLastError = true)] private static extern int inotify_init1(int flags);
    [DllImport("libc", SetLastError = true)] private static extern int inotify_add_watch(SafeFileHandle fd, string path, uint mask);
    [DllImport("libc", SetLastError = true)] private static extern nint read(SafeFileHandle fd, byte[] buffer, nuint count);

    private readonly SafeFileHandle fd;
    private readonly SafeFileHandle wake;
    private readonly byte[] buffer;
    private readonly Dictionary<int, string> folders;

    internal InotifyQueue(string root, int bufferSize)
    {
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

    internal bool Watch(string root, string folder)
    {
        int wd = inotify_add_watch(fd, Path.Combine(root, folder), FileChanges | SelfChanges);
        if (wd < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (folder.Length != 0 && error == global::Android.Systems.OsConstants.Enoent) return true; // Already removed; its parent remains watched.
            throw new IOException(folder, new Win32Exception(error));
        }
        return folders.TryAdd(wd, folder) || folders[wd] == folder;
    }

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

    internal bool Decode(ref Span<byte> bytes, out string folder, out string? leaf, out bool arrival)
    {
        leaf = null;
        arrival = false;
        folder = string.Empty;
        // struct inotify_event: int wd; uint32_t mask, cookie, len; char name[len].
        const int word = sizeof(uint), header = 4 * word;
        int wd = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes[word..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes[(3 * word)..]);
        var name = bytes.Slice(header, length);
        bytes = bytes[(header + length)..];
        if ((mask & (Overflow | Unmount | MoveSelf)) != 0) return false;
        if (!folders.TryGetValue(wd, out folder!))
        {
            if ((mask & Ignored) != 0) return true; // DELETE_SELF retired this watch.
            return false;
        }
        if ((mask & SelfChanges) != 0 && folder.Length != 0) { folders.Remove(wd); return true; }
        if ((mask & (Ignored | SelfChanges)) != 0) return false;
        if (!name.IsEmpty)
        {
            leaf = Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]);
            arrival = (mask & DirectoryEvent) != 0 && (mask & Arrived) != 0;
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PollFd(SafeHandle handle)
    {
        private int fd = handle.DangerousGetHandle().ToInt32();
        private short events = 1; // poll.h POLLIN
        internal short Revents = 0;
    }
    [DllImport("libc", SetLastError = true)] private static extern int poll([In, Out] PollFd[] fds, nuint count, int timeout);

    internal PollFd[] PollDescriptors() => [new(fd), new(wake)];

    internal bool Ready(PollFd[] fds, bool pending)
    {
        if (!pending && poll(fds, (nuint)fds.Length, -1) < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == Interrupted) return false;
            throw new Win32Exception(error);
        }
        if (fds[1].Revents != 0) _ = eventfd_read(wake, out _);
        return true;
    }

    public void Dispose() { fd.Dispose(); wake.Dispose(); }
}
