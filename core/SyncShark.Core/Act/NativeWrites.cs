using SyncShark.Core.LocalFeed;
using System.ComponentModel;
using System.Globalization;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.Act;

/// <summary>Pinned-handle Win32 I/O: opens that never follow the leaf, identity reads, verification, rename and discard by handle.</summary>
internal static class NativeWrites
{
    internal static SafeFileHandle Open(string path,uint access,FileShare share,bool create=false)
    {
        var handle=CreateFileW(DriveIdentity.ToExtendedWindowsPath(path),access,(uint)share,IntPtr.Zero,(uint)(create?FileMode.CreateNew:FileMode.Open),LocalNative.NoRecallAndOpenReparsePoint|LocalNative.BackupSemantics,IntPtr.Zero);
        if(!handle.IsInvalid) return handle;
        var code=Marshal.GetLastWin32Error();
        handle.Dispose();
        throw LocalNative.Native(code);
    }
    internal static void Rename(SafeFileHandle source,SafeFileHandle parent,string name)
    {
        // ntifs.h FILE_RENAME_INFORMATION: pointer-aligned ReplaceIfExists, RootDirectory, then FileNameLength.
        var text=System.Text.Encoding.Unicode.GetBytes(name);
        int length=IntPtr.Size*2,offset=length+sizeof(int);
        var buffer=Marshal.AllocHGlobal(offset+text.Length+IntPtr.Size);
        bool added=false;
        try
        {
            Marshal.WriteIntPtr(buffer,IntPtr.Zero);
            parent.DangerousAddRef(ref added);
            Marshal.WriteIntPtr(buffer,IntPtr.Size,parent.DangerousGetHandle());
            Marshal.WriteInt32(buffer,length,text.Length);
            Marshal.Copy(text,0,buffer+offset,text.Length);
            var status=NtSetInformationFile(source,out _,buffer,(uint)(offset+text.Length+IntPtr.Size),10); // ntifs.h FileRenameInformation
            if(status<0)
            {
                var code=(int)LocalWalk.RtlNtStatusToDosError(status);
                throw LocalNative.Native(code);
            } // winerror.h ERROR_FILE_EXISTS / ERROR_ALREADY_EXISTS
        }
        finally
        {
            if(added) parent.DangerousRelease();
            Marshal.FreeHGlobal(buffer);
        }
    }
    /// <summary>The free blocks this user may fill on a volume, named by its root, and the size of one.</summary>
    internal static (long Blocks, long BlockBytes) FreeSpace(string volumeRoot)
    {
        if(!GetDiskFreeSpaceW(volumeRoot,out var sectors,out var sectorBytes,out var free,out _)) throw LocalNative.Native(Marshal.GetLastWin32Error());
        return (free,(long)sectors*sectorBytes);
    }
    /// <summary>The bytes a volume gets back when this name of a file is discarded: what the file takes up there, which is less than its size
    /// when it is sparse or compressed. None while it has another name, or is read-only and so refuses.</summary>
    internal static long Released(SafeFileHandle handle,HeldInfo info)
    {
        if(info.Links!=1 || info.Attributes.HasFlag(FileAttributes.ReadOnly)) return 0;
        const int FileCompressionInfo=8; // minwinbase.h FILE_INFO_BY_HANDLE_CLASS
        var compression=new long[2]; // winbase.h FILE_COMPRESSION_INFO: the bytes on the volume, then the format and its units.
        if(!GetFileInformationByHandleEx(handle,FileCompressionInfo,compression,(uint)(compression.Length*sizeof(long)))) throw LocalNative.Native(Marshal.GetLastWin32Error());
        return compression[0];
    }
    internal static void Discard(SafeFileHandle handle, bool ignoreReadOnly = false)
    {
        uint delete=ignoreReadOnly ? 0x11u : 1u; // winnt.h DELETE | IGNORE_READONLY_ATTRIBUTE on explicit confirmation
        bool done=ignoreReadOnly
            ? SetFileInformationByHandle(handle,21,ref delete,sizeof(uint))  // minwinbase.h FileDispositionInfoEx
            : SetFileInformationByHandle(handle,4,ref delete,sizeof(byte)); // minwinbase.h FileDispositionInfo
        if(!done) throw LocalNative.Native(Marshal.GetLastWin32Error());
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] internal static extern bool CreateDirectoryW(string path,IntPtr security);
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,[Out] long[] values,uint length);
    [DllImport("kernel32",SetLastError=true)] private static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,ref uint value,uint length);
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern bool GetDiskFreeSpaceW(string root,out uint sectorsPerCluster,out uint bytesPerSector,out uint freeClusters,out uint clusters);
    [DllImport("ntdll")] private static extern int NtSetInformationFile(SafeFileHandle handle,out LocalWalk.IoStatusBlock status,IntPtr info,uint size,int kind);
}
