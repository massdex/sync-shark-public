using System.ComponentModel;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.LocalFeed;

/// <summary>Pinned-handle Win32 I/O: opens that never follow the leaf, identity reads, verification and content reads by handle.</summary>
internal static partial class LocalNative
{
    // Native handles stay open across verification and mutation. OPEN_REPARSE_POINT never follows the leaf.
    internal const uint WriteData=0x40000000; // winnt.h GENERIC_WRITE
    internal const uint MarkAccess = (uint)(FileSystemRights.ReadData | FileSystemRights.ChangePermissions);
    internal const uint DeleteAccess=(uint)FileSystemRights.Delete, Traverse=(uint)FileSystemRights.Traverse,
        ReadAttributes=(uint)FileSystemRights.ReadAttributes, WriteAttributes=(uint)FileSystemRights.WriteAttributes,
        ChangePermissions=(uint)FileSystemRights.ChangePermissions;
    internal static bool IsReparsePoint(FileAttributes a)=>(a&FileAttributes.ReparsePoint)!=0;
    internal const int FileAttributeTagInfo=9, FileIdInfo=18; // minwinbase.h FILE_INFO_BY_HANDLE_CLASS
    internal static HeldInfo Info(SafeFileHandle handle)
    {
        var i=DriveIdentity.Basic(handle);
        DirectoryIdentity identity;
        try { identity=DriveIdentity.IdentityOf(handle,i); }
        catch(Win32Exception e) { throw Native(e.NativeErrorCode); }
        return new(identity,i.FileAttributes,
            checked((long)(((ulong)i.FileSizeHigh<<32)|i.FileSizeLow)),
            DateTimeOffset.FromFileTime(((long)i.LastWriteTime.dwHighDateTime<<32)|(uint)i.LastWriteTime.dwLowDateTime).ToUniversalTime(),i.NumberOfLinks);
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
    /// <summary>When the file system last noted a change of the file, in its data or anything else. Setting the time of writing back moves it forward.</summary>
    internal static long Changed(SafeFileHandle handle) => TimesOf(handle).Change;
    /// <summary>The times and attributes of the file as the file system holds them.</summary>
    internal static BasicInfo TimesOf(SafeFileHandle handle)
    {
        const int FileBasicInfo=0; // minwinbase.h FILE_INFO_BY_HANDLE_CLASS
        if(!GetFileInformationByHandleEx(handle,FileBasicInfo,out BasicInfo basic,(uint)Marshal.SizeOf<BasicInfo>())) throw Native(Marshal.GetLastWin32Error());
        return basic;
    }
    internal static LocalFacts Facts(SafeFileHandle handle) => Facts(handle,Info(handle));
    internal static LocalFacts Facts(SafeFileHandle handle,HeldInfo info) => Facts(handle,info,out _,false);
    internal static LocalFacts Facts(SafeFileHandle handle,HeldInfo info,out bool needsMark,bool nominate) => Facts(handle,info,out needsMark,out _,nominate);
    /// <summary>The facts, with the version that an online-only file names from the same look at it.</summary>
    internal static LocalFacts Facts(SafeFileHandle handle,HeldInfo info,out bool needsMark,out (string Rev,string Hash,long Size)? version,bool nominate)
    {
        var attrs=info.Attributes;
        var skip=Classify(handle,ref attrs,info.Size,out _,out needsMark,out version,nominate);
        return new(info.Folder,unchecked((long)info.Identity.FileId),skip is not null ? -1 : info.Folder ? 0 : info.Size,info.Folder ? 0 : info.Modified.UtcTicks,attrs) { SkipReason = skip };
    }
    internal static TextKey? Classify(SafeFileHandle handle,ref FileAttributes attributes,long size,out bool blocks,out bool needsMark,bool nominate) =>
        Classify(handle,ref attributes,size,out blocks,out needsMark,out _,nominate);
    private static TextKey? Classify(SafeFileHandle handle,ref FileAttributes attributes,long size,out bool blocks,out bool needsMark,out (string Rev,string Hash,long Size)? version,bool nominate)
    {
        blocks = false; needsMark = false;
        version = null;
        if (!attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            const uint noReparseTag = 0; // winnt.h: IO_REPARSE_TAG_RESERVED_ZERO; ordinary files have no tag.
            var ordinary = Placeholders.Skip(attributes,noReparseTag);
            blocks = ordinary == TextKey.SkipUnreadable; // An unread directory can hide placeholders below it.
            needsMark = ordinary is null;
            return ordinary;
        }
        if(!GetFileInformationByHandleEx(handle,FileAttributeTagInfo,out AttributeTag tag,(uint)Marshal.SizeOf<AttributeTag>())) throw Native(Marshal.GetLastWin32Error());
        var attrs = tag.Attributes;
        var skip = Placeholders.Skip(attrs,tag.Tag);
        if (!Placeholders.IsCloudFilesReparseTag(tag.Tag)) return skip;
        blocks = LocalFacts.IsOnlineOnlyAttributes(attrs);
        bool folder = attrs.HasFlag(FileAttributes.Directory);
        if (folder && (!nominate || skip is not null || CloudFiles.IsInSync(attrs,tag.Tag))) return skip;
        try
        {
            (version, var disk) = CloudFiles.CfGetPlaceholderInfo(handle,out var inSync,out var ownedFolder);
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
    [StructLayout(LayoutKind.Sequential)] internal struct AttributeTag { public FileAttributes Attributes; public uint Tag; }
    [DllImport("kernel32",SetLastError=true)] internal static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out AttributeTag tag,uint length);
    // winbase.h FILE_BASIC_INFO; cfapi.h CF_FS_METADATA begins with it.
    [StructLayout(LayoutKind.Sequential)] internal struct BasicInfo { public long Creation, Access, Write, Change; public FileAttributes Attributes; }
    [DllImport("kernel32",SetLastError=true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out BasicInfo basic,uint length);
}
