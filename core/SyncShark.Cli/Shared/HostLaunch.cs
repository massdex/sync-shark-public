using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

/// <summary>Starts the host and waits until it answers; the command line and the Desktop start it the same way.</summary>
internal static class HostLaunch
{
    // The line HostServer.Ready writes once the host answers calls.
    private const string HostReady = "1";
    /// <summary>Launch the sibling host only after definite absence and wait for its private readiness response.</summary>
    public static Task<int> StartAsync(CancellationToken ct) =>
        StartAsync(Path.Combine(AppContext.BaseDirectory, InstallerNames.HostExecutable), ResourceNames.HostReadyArgument, ct);

    /// <summary>Inherit only the readiness pipe so the caller's readers can observe EOF.</summary>
    public static async Task<int> StartAsync(string exe, string arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var ready = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var host = Launch(exe, arguments, ready.ClientSafePipeHandle);
        ready.DisposeLocalCopyOfClientHandle();
        using var reader = new StreamReader(ready);
        var line = await reader.ReadLineAsync(ct);
        if (line == HostReady) return CliSyntax.SuccessExitCode;
        if (line != null) throw new InvalidDataException(ResourceNames.HostReadyArgument);
        // Wait on the original process handle: a replacement process cannot supply the exit code.
        using var exited = new EventWaitHandle(false, EventResetMode.ManualReset);
        exited.SafeWaitHandle = new SafeWaitHandle(host.DangerousGetHandle(), ownsHandle: false);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(exited, (_, _) => completion.TrySetResult(), null, Timeout.Infinite, true);
        try { await completion.Task.WaitAsync(ct); }
        finally { wait.Unregister(null); }
        if (!GetExitCodeProcess(host, out var code)) throw new Win32Exception();
        return code != 0 ? unchecked((int)code) : CliSyntax.TransientExitCode;
    }

    // winbase.h: PROC_THREAD_ATTRIBUTE_HANDLE_LIST, STARTF_USESTDHANDLES, EXTENDED_STARTUPINFO_PRESENT, CREATE_NO_WINDOW.
    private const int HandleList = 0x00020002, UseStdHandles = 0x100;
    private const uint ExtendedStartupInfo = 0x00080000, NoWindow = 0x08000000;

    private static SafeProcessHandle Launch(string exe, string arguments, SafePipeHandle stdout)
    {
        nint size = default;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        nint handles = 0;
        bool initialized = false;
        try {
            initialized = InitializeProcThreadAttributeList(list, 1, 0, ref size);
            if (!initialized) throw new Win32Exception();
            handles = Marshal.AllocHGlobal(IntPtr.Size);
            var output = stdout.DangerousGetHandle();
            Marshal.WriteIntPtr(handles, output);
            if (!UpdateProcThreadAttribute(list, 0, HandleList, handles, IntPtr.Size, 0, 0)) throw new Win32Exception();
            var info = new StartupInfoEx { cb = Marshal.SizeOf<StartupInfoEx>(), dwFlags = UseStdHandles,
                hStdOutput = output, lpAttributeList = list };
            if (!CreateProcessW(exe, new StringBuilder().Append('"').Append(exe).Append('"').Append(' ').Append(arguments), 0, 0, true,
                    ExtendedStartupInfo | NoWindow, 0, Path.GetDirectoryName(exe), ref info, out var process)) throw new Win32Exception();
            CloseHandle(process.hThread);
            return new SafeProcessHandle(process.hProcess, true);
        } finally {
            if (initialized) DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(list);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfoEx {
        public int cb;
        public nint lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError, lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation {
        public nint hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string exe, StringBuilder command, nint processAttributes, nint threadAttributes,
        bool inheritHandles, uint flags, nint environment, string? directory, ref StartupInfoEx info, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);
}
