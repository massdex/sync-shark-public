using System.ComponentModel;
using System.Globalization;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.LocalFeed;

/// <summary>Pinned-handle Win32 I/O: opens that never follow the leaf, identity reads, verification, rename and discard by handle.</summary>
internal static class LocalNative
{
    // Native handles stay open across verification and mutation. OPEN_REPARSE_POINT never follows the leaf.
    internal const uint ReadData=0x80000000, WriteData=0x40000000; // winnt.h GENERIC_READ, GENERIC_WRITE
    internal const uint DeleteAccess=(uint)FileSystemRights.Delete, Traverse=(uint)FileSystemRights.Traverse,
        ReadAttributes=(uint)FileSystemRights.ReadAttributes, WriteAttributes=(uint)FileSystemRights.WriteAttributes;
    internal static bool IsLink(FileAttributes a)=>(a&FileAttributes.ReparsePoint)!=0;
    internal const uint BackupSemantics=0x02000000; // winbase.h FILE_FLAG_BACKUP_SEMANTICS
    private const uint OpenReparsePoint=0x00200000; // winbase.h FILE_FLAG_OPEN_REPARSE_POINT
    internal const uint NoRecallAndOpenReparsePoint=DriveIdentity.OpenNoRecall | OpenReparsePoint;
    internal const int FileAttributeTagInfo=9, FileIdInfo=18; // minwinbase.h FILE_INFO_BY_HANDLE_CLASS
    private const uint HResultFromWin32Base=0x80070000; // winerror.h HRESULT_FROM_WIN32: severity error, FACILITY_WIN32
    internal static SafeFileHandle Open(string path, uint access, FileShare share) => throw new NotImplementedException();
    internal static IOException Native(int code) => throw new NotImplementedException();
    internal static HeldInfo Info(SafeFileHandle handle) => throw new NotImplementedException();
}
