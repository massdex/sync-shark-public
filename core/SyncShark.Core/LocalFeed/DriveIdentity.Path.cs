using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace SyncShark.Core.LocalFeed;

/// <summary>Resolves Windows drive paths and identities for local filesystem operations.</summary>
public static partial class DriveIdentity
{
    // winbase.h FILE_FLAG_OPEN_NO_RECALL: do not recall an object that changed since its parent listed it.
    internal const uint OpenNoRecall = 0x00100000;
    /// <summary>Returns the fully qualified spelling for an absolute-path Win32 call, never for stored paths.</summary>
    public static string ToExtendedWindowsPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith("\\\\?\\", StringComparison.Ordinal)) return fullPath;
        return fullPath.StartsWith("\\\\", StringComparison.Ordinal)
            ? "\\\\?\\UNC\\" + fullPath[2..]
            : "\\\\?\\" + fullPath;
    }

    internal static ByHandleFileInformation Basic(SafeFileHandle h) => GetFileInformationByHandle(h,out var b) ? b : throw LocalNative.Native(Marshal.GetLastWin32Error());
    internal struct ByHandleFileInformation
    {
        public FileAttributes FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetFileInformationByHandle(SafeFileHandle h,out ByHandleFileInformation info);
}
