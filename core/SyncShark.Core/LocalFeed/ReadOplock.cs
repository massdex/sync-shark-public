using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static SyncShark.Core.LocalFeed.LocalNative;

namespace SyncShark.Core.LocalFeed;

/// <summary>Proof that this handle held a Read oplock until the caller finished reading.</summary>
internal sealed class ReadOplock : IDisposable
{
    private const uint RequestOplock = 0x00090240; // winioctl.h FSCTL_REQUEST_OPLOCK
    // winioctl.h REQUEST_OPLOCK_CURRENT_VERSION, OPLOCK_LEVEL_CACHE_READ, REQUEST_OPLOCK_INPUT_FLAG_REQUEST.
    private const ushort CurrentVersion = 1;
    private const uint CacheRead = 1, RequestFlag = 1;
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public ushort Version, Length; public uint Level, Flags; }
    // winioctl.h REQUEST_OPLOCK_OUTPUT_BUFFER; its contents are not evidence of an intact grant.
    [StructLayout(LayoutKind.Sequential)]
    private struct Output { public ushort Version, Length; public uint OriginalOplockLevel, NewOplockLevel, Flags, AccessMode; public ushort ShareMode; }
    private static readonly int OutputBytes = Marshal.SizeOf<Output>();
    private readonly SafeFileHandle handle;
    private readonly IOException inUse;
    private readonly ManualResetEvent completed = new(false);
    private IntPtr operation;
    private bool pending, intact;

    internal ReadOplock(SafeFileHandle handle, IOException inUse)
    {
        this.handle = handle;
        this.inUse = inUse;
        try
        {
            int overlapBytes = Marshal.SizeOf<NativeOverlapped>(), inputBytes = Marshal.SizeOf<Input>();
            operation = Marshal.AllocHGlobal(overlapBytes + inputBytes + OutputBytes);
            // The low bit suppresses a completion packet on the async FileStream's port.
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = completed.SafeWaitHandle.DangerousGetHandle() | 1 }, operation, false);
            var input = operation + overlapBytes;
            Marshal.StructureToPtr(new Input { Version = CurrentVersion, Length = (ushort)inputBytes, Level = CacheRead, Flags = RequestFlag }, input, false);
            pending = !DeviceIoControlOverlapped(handle, RequestOplock, input, inputBytes, input + inputBytes, OutputBytes, out _, operation)
                && Marshal.GetLastWin32Error() == ErrorIoPending;
            if (!pending) throw inUse;
        }
        catch { Dispose(); throw; }
    }

    internal void Verify()
    {
        Dispose();
        if (!intact) throw inUse;
    }

    public void Dispose()
    {
        if (pending)
        {
            bool cancelled = CancelIoEx(handle, operation);
            bool broken = GetOverlappedResult(handle, operation, out _, true);
            intact = cancelled && !broken && Marshal.GetLastWin32Error() == ErrorOperationAborted;
            pending = false;
        }
        Marshal.FreeHGlobal(operation);
        operation = IntPtr.Zero;
        completed.Dispose();
    }
}
