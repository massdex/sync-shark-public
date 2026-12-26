using System;
using System.IO;
using System.IO.Pipes;
using System.ComponentModel;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

/// <summary>The host and the installer reserve the same local first pipe instance.</summary>
public static class HostPipeAdmission
{
    internal const int AccessDenied=5; // winerror.h ERROR_ACCESS_DENIED
    public static NamedPipeServerStream Listen(string name, bool first)
    {
        // NamedPipeServerStream passes PipeOptions as open flags, not pipe modes.
        // Match its CurrentUserOnly DACL and owner; reject network clients in CreateNamedPipeW itself.
        using (var identity=WindowsIdentity.GetCurrent()) {
            var owner=identity.Owner;
            if (owner == null) throw new UnauthorizedAccessException();
            var security=new PipeSecurity();
            security.SetOwner(owner);
            security.AddAccessRule(new PipeAccessRule(owner,PipeAccessRights.FullControl,AccessControlType.Allow));
            var pinned=GCHandle.Alloc(security.GetSecurityDescriptorBinaryForm(),GCHandleType.Pinned);
            try {
                var attributes=new SecurityAttributes { Length=Marshal.SizeOf<SecurityAttributes>(), Descriptor=pinned.AddrOfPinnedObject(), Inherit=0 };
                var options=PipeOptions.Asynchronous | (first ? (PipeOptions)0x00080000 /* FILE_FLAG_FIRST_PIPE_INSTANCE */ : PipeOptions.None);
                const uint RejectRemoteClients=0x8; // winbase.h PIPE_REJECT_REMOTE_CLIENTS; byte type/read mode and WAIT are zero.
                var handle=CreateNamedPipe(@"\\.\pipe\"+name,(int)options | (int)PipeDirection.InOut,RejectRemoteClients,
                    byte.MaxValue,0,0,0,ref attributes); // winbase.h PIPE_UNLIMITED_INSTANCES; system-default buffers and wait.
                try {
                    if(handle.IsInvalid) {
                        int hr=Marshal.GetHRForLastWin32Error();
                        var error=new Win32Exception(hr & ushort.MaxValue);
                        if(error.NativeErrorCode==AccessDenied) throw new UnauthorizedAccessException(error.Message,error);
                        throw new IOException(error.Message,hr);
                    }
                    return new NamedPipeServerStream(PipeDirection.InOut,true,false,handle);
                } catch {
                    handle.Dispose();
                    throw;
                }
            } finally {pinned.Free();}
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes {
        public int Length;
        public IntPtr Descriptor;
        public int Inherit;
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern SafePipeHandle CreateNamedPipe(string name,int openMode,uint pipeMode,uint instances,uint output,uint input,uint timeout,ref SecurityAttributes attributes);

}
