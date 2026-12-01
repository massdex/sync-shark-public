using System.ComponentModel;
using System.Globalization;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.LocalFeed;

/// <summary>Pinned-handle Win32 I/O: opens that never follow the leaf, identity reads, verification and content reads by handle.</summary>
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
    internal static SafeFileHandle Open(string path,uint access,FileShare share)
    {
        var handle=CreateFileW(DriveIdentity.ToExtendedWindowsPath(path),access,(uint)share,IntPtr.Zero,(uint)FileMode.Open,NoRecallAndOpenReparsePoint|BackupSemantics,IntPtr.Zero);
        if(!handle.IsInvalid) return handle;
        var code=Marshal.GetLastWin32Error(); handle.Dispose(); throw Native(code);
    }
    internal static string FinalPath(SafeFileHandle handle) => IdentityPaths.FinalPath(handle);
    internal static string Domain(DirectoryIdentity id)=>id.VolumeSerialNumber.ToString(CultureInfo.InvariantCulture);
    internal static IOException Native(int code)=>new(new Win32Exception(code).Message,unchecked((int)(HResultFromWin32Base|(uint)code)));
    internal static HeldInfo Info(SafeFileHandle handle)
    {
        if(!GetFileInformationByHandle(handle,out var i)) throw Native(Marshal.GetLastWin32Error());
        var identity=new DirectoryIdentity(i.Volume,((ulong)i.IndexHigh<<32)|i.IndexLow,null);
        if(GetFileInformationByHandleEx(handle,FileIdInfo,out WideId wide,(uint)Marshal.SizeOf<WideId>())) identity=new(wide.Volume,wide.Low,wide.High);
        else
        {
            var error=Marshal.GetLastWin32Error();
            if(!LocalErrors.FileIdInfoUnsupported(error)) throw Native(error);
        }
        return new(identity,(FileAttributes)i.Attributes,
            checked((long)(((ulong)i.SizeHigh<<32)|i.SizeLow)),DateTimeOffset.FromFileTime(((long)i.WriteHigh<<32)|i.WriteLow).ToUniversalTime());
    }
    // The metadata handle selected the object, not just a reusable pathname. Reclassify on the data handle
    // before reading even one byte. A receipt takes its metadata and digest under this one writer-denying open.
    internal static FileStream ReadContent(SafeFileHandle metadata,string path,FileShare share,out HeldInfo observed)
    {
        var before=Info(metadata);
        if(before.Folder || Classify(metadata,before.Attributes) is not null) throw new ChangedUnderneathException(path);
        var bytes=CreateFileW(DriveIdentity.ToExtendedWindowsPath(path),ReadData,(uint)share,IntPtr.Zero,(uint)FileMode.Open,NoRecallAndOpenReparsePoint,IntPtr.Zero);
        try
        {
            if(bytes.IsInvalid) throw Native(Marshal.GetLastWin32Error());
            observed=Info(bytes);
            if(observed.Identity!=before.Identity || observed.Folder || Classify(bytes,observed.Attributes) is not null)
                throw new ChangedUnderneathException(path);
            return new FileStream(bytes,FileAccess.Read);
        }
        catch { bytes.Dispose(); throw; }
    }
    internal static TextKey? Classify(SafeFileHandle handle,FileAttributes attributes)
    {
        // Plain files have no reparse tag or recall attributes to classify.
        if((attributes & ~(FileAttributes.Normal|FileAttributes.Archive|FileAttributes.Directory))==0) return null;
        if(!GetFileInformationByHandleEx(handle,FileAttributeTagInfo,out AttributeTag tag,(uint)Marshal.SizeOf<AttributeTag>())) throw Native(Marshal.GetLastWin32Error());
        return Placeholders.Skip(attributes,tag.Tag);
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileInfoNative
    { public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow; }
    [StructLayout(LayoutKind.Sequential)] private struct AttributeTag { public uint Attributes,Tag; }
    [StructLayout(LayoutKind.Sequential)] private struct WideId { public ulong Volume,Low,High; }
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out WideId id,uint length);
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out AttributeTag tag,uint length);
}
