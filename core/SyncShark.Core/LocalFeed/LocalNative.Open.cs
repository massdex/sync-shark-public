using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace SyncShark.Core.LocalFeed;

internal static partial class LocalNative
{
    internal const uint ReadData=0x80000000; // winnt.h GENERIC_READ
    internal const uint BackupSemantics=0x02000000; // winbase.h FILE_FLAG_BACKUP_SEMANTICS
    private const uint OpenReparsePoint=0x00200000; // winbase.h FILE_FLAG_OPEN_REPARSE_POINT
    internal const uint NoRecallAndOpenReparsePoint=DriveIdentity.OpenNoRecall | OpenReparsePoint;
    private const uint HResultFromWin32Base=0x80070000; // winerror.h HRESULT_FROM_WIN32: severity error, FACILITY_WIN32
    internal static IOException Native(int code)=>new(new Win32Exception(code).Message,unchecked((int)(HResultFromWin32Base|(uint)code)));
    internal static SafeFileHandle Open(string path,uint access,FileShare share)
    {
        var handle=CreateFileW(DriveIdentity.ToExtendedWindowsPath(path),access,(uint)share,IntPtr.Zero,(uint)FileMode.Open,NoRecallAndOpenReparsePoint|BackupSemantics,IntPtr.Zero);
        if(!handle.IsInvalid) return handle;
        var code=Marshal.GetLastWin32Error(); handle.Dispose(); throw Native(code);
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] internal static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
}
