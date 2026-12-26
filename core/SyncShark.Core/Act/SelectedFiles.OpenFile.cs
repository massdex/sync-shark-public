#if WINDOWS
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Act;

/// <summary>Windows file-picker targets: pin each physical directory through the operation, never follow a reparse-point substitution.</summary>
public static partial class SelectedFiles
{
    /// <summary>Open only a single-link ordinary file, denying writes and replacement until the caller releases it.</summary>
    public static FileStream OpenFile(string path) {
        var h=LocalNative.Open(path,LocalNative.ReadData,FileShare.Read);
        try {
            var info=DriveIdentity.Basic(h);
            if ((info.FileAttributes & (FileAttributes.ReparsePoint|FileAttributes.Directory))!=0 || info.NumberOfLinks!=1) throw new InvalidDataException();
            return new FileStream(h,FileAccess.Read);
        } catch
        {
            h.Dispose();
            throw;
        }
    }
}
#endif
