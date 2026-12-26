using System.Buffers.Binary;
using static SyncShark.Core.LocalFeed.LocalNative;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.LocalFeed;

/// <summary>Owns the volume handles and native journal control requests.</summary>
internal static class JournalDevice
{
    private const uint FsctlQueryUsnJournal = 0x000900f4; // winioctl.h FSCTL_QUERY_USN_JOURNAL
    // winioctl.h USN_JOURNAL_DATA_V2 is 80 bytes.
    private const int JournalStateBufferBytes = 80;
    // winioctl.h USN_JOURNAL_DATA_V0 is 56 bytes.
    private const int JournalStateBytes = 56;
    // Its field offsets after UsnJournalID.
    private const int FirstUsnOffset = 8, NextUsnOffset = 16, LowestValidUsnOffset = 24;
    internal static bool TryGetVolumePath(string rootPath, out string volumePath)
    {
        volumePath = string.Empty;
        if (rootPath.StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase)) { volumePath=rootPath.TrimEnd('\\'); return true; }
        var full = Path.GetFullPath(rootPath);
        var root = Path.GetPathRoot(full);
        if (root is not [_, ':', ..]) return false;
        volumePath = "\\\\.\\" + char.ToUpperInvariant(root[0]) + ":";
        return true;
    }

    internal static bool TryQueryJournalState(string rootPath,
        out (ulong JournalId, ulong FirstUsn, ulong NextUsn, ulong LowestValidUsn) state, out int? error)
    {
        state = default;
        error = null; // Stays null when Windows reported no error: a reply that is too short or contradicts itself.
        if (!TryGetVolumePath(rootPath, out var volumePath)) return false;
        using var handle = OpenReadOnlyVolume(volumePath);
        if (handle.IsInvalid) { error = Marshal.GetLastWin32Error(); return false; }
        var buffer = new byte[JournalStateBufferBytes];
        if (!DeviceIoControlBytes(handle, FsctlQueryUsnJournal, null, 0, buffer, buffer.Length,
                out var bytesReturned, IntPtr.Zero))
        {
            error = Marshal.GetLastWin32Error();
            return false;
        }
        if (bytesReturned < JournalStateBytes) return false;
        var journalId = BinaryPrimitives.ReadUInt64LittleEndian(buffer);
        var firstUsn = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(FirstUsnOffset));
        var nextUsn = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(NextUsnOffset));
        var lowestValidUsn = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(LowestValidUsnOffset));
        if (journalId == 0 || nextUsn < firstUsn || lowestValidUsn > nextUsn) return false;
        state = (journalId, firstUsn, nextUsn, lowestValidUsn);
        return true;
    }

    /// <summary>Completes one journal page request without holding a thread; the error is zero when the page was read.</summary>
    // One overlapped request: the pinned buffers, pending wait and finally cleanup share one overlapped-structure lifetime.
    internal static async Task<(int Error, int Returned)> ReadPageAsync(SafeFileHandle device, uint controlCode, byte[] input, byte[] output,
        CancellationToken ct)
    {
        var inputBuffer = Marshal.AllocHGlobal(input.Length);
        var overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        var pinned = default(GCHandle);
        using var completed = new ManualResetEvent(false);
        try
        {
            Marshal.Copy(input, 0, inputBuffer, input.Length);
            Marshal.StructureToPtr(new NativeOverlapped
            {
                // Win32's low event bit keeps our manual completion off a FileStream-bound IO completion port.
                EventHandle = (IntPtr)(completed.SafeWaitHandle.DangerousGetHandle().ToInt64() | 1)
            }, overlapped, false);
            // The kernel writes the page directly into this pinned buffer for the pending I/O's lifetime.
            pinned = GCHandle.Alloc(output, GCHandleType.Pinned);
            var error = DeviceIoControlOverlapped(device, controlCode, inputBuffer, input.Length,
                pinned.AddrOfPinnedObject(), output.Length, out _, overlapped) ? 0 : Marshal.GetLastWin32Error();
            if (error == ErrorIoPending)
            {
                var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var wait = ThreadPool.RegisterWaitForSingleObject(completed, (_, _) => signalled.SetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
                // A cancelled request also signals the event, so the buffers are never freed under the kernel.
                try { using (ct.Register(() => CancelIoEx(device, overlapped))) await signalled.Task; }
                finally { wait.Unregister(null); }
                error = 0;
            }
            var returned = 0;
            if (error == 0 && !GetOverlappedResult(device, overlapped, out returned, false)) error = Marshal.GetLastWin32Error();
            if (error == ErrorOperationAborted) ct.ThrowIfCancellationRequested();
            return (error, returned);
        }
        finally
        {
            if (pinned.IsAllocated) pinned.Free();
            Marshal.FreeHGlobal(overlapped);
            Marshal.FreeHGlobal(inputBuffer);
        }
    }

    internal static SafeFileHandle OpenReadOnlyVolume(string volumePath, bool overlapped = false)
    {
        var overlappedFlag = overlapped ? (uint)FileOptions.Asynchronous : 0;
        var handle = CreateFileW(volumePath, LocalNative.ReadData, (uint)(FileShare.ReadWrite | FileShare.Delete),
            IntPtr.Zero, (uint)FileMode.Open, overlappedFlag, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        // Standard users can query/read the unprivileged journal through the volume's root
        // directory handle. A zero-access raw device handle opens but returns INVALID_FUNCTION
        // on current Windows; do not mistake that for an unavailable NTFS journal.
        var directory = (volumePath.StartsWith(@"\\.\",StringComparison.Ordinal) ? volumePath[4..] : volumePath) + "\\";
        return CreateFileW(directory, 0, (uint)(FileShare.ReadWrite | FileShare.Delete),
            IntPtr.Zero, (uint)FileMode.Open, LocalNative.BackupSemantics | overlappedFlag, IntPtr.Zero);
    }

    [DllImport("kernel32.dll", EntryPoint="DeviceIoControl", SetLastError=true)]
    private static extern bool DeviceIoControlBytes(SafeFileHandle device,uint code,byte[]? input,int inputSize,byte[] output,int outputSize,out int count,IntPtr overlapped);
}
