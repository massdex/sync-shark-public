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
    internal const uint MarkAccess = (uint)(FileSystemRights.ReadData | FileSystemRights.ChangePermissions);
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
            checked((long)(((ulong)i.SizeHigh<<32)|i.SizeLow)),DateTimeOffset.FromFileTime(((long)i.WriteHigh<<32)|i.WriteLow).ToUniversalTime(),i.Links);
    }
    // The metadata handle selected the object, not just a reusable pathname. Reclassify on the data handle
    // before reading even one byte. A receipt takes its metadata and digest under this one writer-denying open.
    internal static FileStream ReadContent(SafeFileHandle metadata,string path,FileShare share,out LocalFacts observed,out ReadOplock? proof,IOException? inUse=null)
    {
        var before=Info(metadata);
        if(before.Folder || LocalFacts.IsOnlineOnlyAttributes(before.Attributes) || Facts(metadata,before).Size < 0) throw new ChangedUnderneathException(path);
        var bytes=CreateFileW(DriveIdentity.ToExtendedWindowsPath(path),ReadData,(uint)share,IntPtr.Zero,(uint)FileMode.Open,NoRecallAndOpenReparsePoint | (uint)(inUse != null ? FileOptions.Asynchronous : FileOptions.None),IntPtr.Zero);
        proof=null;
        try
        {
            if(bytes.IsInvalid) throw Native(Marshal.GetLastWin32Error());
            if(inUse!=null) proof=new ReadOplock(bytes,inUse);
            var after=Info(bytes);
            observed=Facts(bytes,after);
            if(after.Identity!=before.Identity || after.Folder || LocalFacts.IsOnlineOnlyAttributes(after.Attributes) || observed.Size < 0)
                throw new ChangedUnderneathException(path);
            return inUse!=null ? new FileStream(bytes,FileAccess.Read,1,isAsync:true) : new FileStream(bytes,FileAccess.Read);
        }
        catch { proof?.Dispose(); bytes.Dispose(); throw; }
    }
    internal static LocalFacts Facts(SafeFileHandle handle) => Facts(handle,Info(handle));
    internal static LocalFacts Facts(SafeFileHandle handle,HeldInfo info)
    {
        return Facts(handle,info,out _,false);
    }
    internal static LocalFacts Facts(SafeFileHandle handle,HeldInfo info,out bool needsMark,bool nominate)
    {
        var attrs=info.Attributes;
        var skip=Classify(handle,ref attrs,info.Size,out _,out needsMark,nominate);
        return new(info.Folder,unchecked((long)info.Identity.FileId),skip is not null ? -1 : info.Folder ? 0 : info.Size,info.Folder ? 0 : info.Modified.UtcTicks,attrs) { SkipReason = skip };
    }
    internal static TextKey? Classify(SafeFileHandle handle,ref FileAttributes attributes,long size,out bool blocks) =>
        Classify(handle,ref attributes,size,out blocks,out _,false);
    internal static TextKey? Classify(SafeFileHandle handle,ref FileAttributes attributes,long size,out bool blocks,out bool needsMark,bool nominate)
    {
        blocks = false; needsMark = false;
        if (!attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            const uint noReparseTag = 0; // winnt.h: IO_REPARSE_TAG_RESERVED_ZERO; ordinary files have no tag.
            var ordinary = Placeholders.Skip(attributes,noReparseTag);
            blocks = ordinary == TextKey.SkipUnreadable; // An unread directory can hide placeholders below it.
            needsMark = ordinary is null;
            return ordinary;
        }
        if(!GetFileInformationByHandleEx(handle,FileAttributeTagInfo,out AttributeTag tag,(uint)Marshal.SizeOf<AttributeTag>())) throw Native(Marshal.GetLastWin32Error());
        var attrs = (FileAttributes)tag.Attributes;
        var skip = Placeholders.Skip(attrs,tag.Tag);
        if (!Placeholders.IsCloudFilesReparseTag(tag.Tag)) return skip;
        blocks = LocalFacts.IsOnlineOnlyAttributes(attrs);
        bool folder = attrs.HasFlag(FileAttributes.Directory);
        if (folder && (!nominate || skip is not null || CloudFiles.IsInSync(attrs,tag.Tag))) return skip;
        try
        {
            var (version, disk) = CloudFiles.CfGetPlaceholderInfo(handle,out var inSync,out var ownedFolder);
            if (folder) { needsMark = ownedFolder && !inSync; return skip; }
            if (version is not null) { needsMark = !blocks && !inSync; blocks = false; return null; }
            if (skip is null && !LocalFacts.IsOnlineOnlyAttributes(attributes) && disk == size)
            {
                // Ignore foreign pin intent until agreement establishes our identity.
                needsMark = !inSync;
                attributes &= ~LocalFacts.CloudMask;
                return null;
            }
            return skip ?? TextKey.SkipSpecial;
        }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is COMException or InvalidDataException)
        {
            if (folder) return skip; // An unavailable Explorer badge must not hide a directory.
            blocks = true;
            return TextKey.SkipUnreadable;
        }
    }
    internal const int ErrorOperationAborted = 995; // winerror.h ERROR_OPERATION_ABORTED
    internal const int ErrorIoPending = 997; // winerror.h ERROR_IO_PENDING

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControlOverlapped(SafeFileHandle device, uint controlCode,
        IntPtr inputBuffer, int inputSize, IntPtr outputBuffer, int outputSize, out int bytesReturned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped,
        out int bytesTransferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);
    [StructLayout(LayoutKind.Sequential)] private struct FileInfoNative
    { public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow; }
    [StructLayout(LayoutKind.Sequential)] private struct AttributeTag { public uint Attributes,Tag; }
    [StructLayout(LayoutKind.Sequential)] private struct WideId { public ulong Volume,Low,High; }
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out WideId id,uint length);
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out AttributeTag tag,uint length);
}
