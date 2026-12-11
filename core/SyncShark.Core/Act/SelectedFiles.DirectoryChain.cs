#if WINDOWS
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Act;

/// <summary>Transfers user-selected files while holding the required local paths.</summary>
public static partial class SelectedFiles
{
    /// <summary>Keep each selected directory in place while allowing files to be published into it.</summary>
    public sealed class DirectoryChain : IDisposable
    {
        private readonly Stack<SafeFileHandle> held = new();
        internal SafeFileHandle Last => held.Peek();
        /// <summary>Hold an ordinary directory and its ancestors without allowing rename or substitution.</summary>
        public DirectoryChain(string directory) : this(directory,CheckOrdinaryDirectory) { }
        internal DirectoryChain(string directory,Action<SafeFileHandle,string> check)
        {
            if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException(nameof(directory));
            string full=Path.GetFullPath(directory), current=Path.GetPathRoot(full)!;
            try {
                Hold(current);
                foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries)) {
                    current=Path.Combine(current,part); Hold(current);
                }
            } catch { Dispose(); throw; }
            void Hold(string path) {
                var h=LocalNative.Open(path,(uint)(FileSystemRights.ReadAttributes|FileSystemRights.Traverse),FileShare.ReadWrite);
                held.Push(h); check(h,path);
            }
        }
        /// <summary>Releases the directory handles held for this operation.</summary>
        public void Dispose(){while(held.TryPop(out var h))h.Dispose();}
    }

    private static void CheckOrdinaryDirectory(SafeFileHandle h,string path) {
        if ((DriveIdentity.Basic(h).FileAttributes & (FileAttributes.ReparsePoint|FileAttributes.Directory)) != FileAttributes.Directory)
            throw new InvalidDataException(path);
    }

    /// <summary>Open only a single-link ordinary file, denying writes and replacement until the caller releases it.</summary>
    public static FileStream OpenFile(string path) {
        var h=LocalNative.Open(path,LocalNative.ReadData,FileShare.Read);
        try {
            var info=DriveIdentity.Basic(h);
            if ((info.FileAttributes & (FileAttributes.ReparsePoint|FileAttributes.Directory))!=0 || info.NumberOfLinks!=1) throw new InvalidDataException();
            return new FileStream(h,FileAccess.Read);
        } catch { h.Dispose(); throw; }
    }
}
#endif
