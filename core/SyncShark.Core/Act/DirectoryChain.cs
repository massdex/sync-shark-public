#if WINDOWS
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Act;

/// <summary>Keep each selected directory in place while allowing files to be published into it.</summary>
public sealed class DirectoryChain : IDisposable
{
    private readonly HeldFolders held = new();
    internal SafeFileHandle Last => held.Last;
    /// <summary>Hold an ordinary directory and its ancestors without allowing rename or substitution.</summary>
    public DirectoryChain(string directory) : this(directory,CheckOrdinaryDirectory) { }
    internal DirectoryChain(string directory,Action<SafeFileHandle,string> check)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException(nameof(directory));
        string full=Path.GetFullPath(directory), current=Path.GetPathRoot(full)!;
        try {
            Hold(current);
            foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries)) {
                current=Path.Combine(current,part);
                Hold(current);
            }
        } catch
        {
            Dispose();
            throw;
        }
        void Hold(string path) {
            var h=LocalNative.Open(path,(uint)(FileSystemRights.ReadAttributes|FileSystemRights.Traverse),FileShare.ReadWrite);
            held.Add(h);
            check(h,path);
        }
    }
    /// <summary>Releases the directory handles held for this operation.</summary>
    public void Dispose() => held.Dispose();

    private static void CheckOrdinaryDirectory(SafeFileHandle h,string path) {
        if ((DriveIdentity.Basic(h).FileAttributes & (FileAttributes.ReparsePoint|FileAttributes.Directory)) != FileAttributes.Directory)
            throw new InvalidDataException(path);
    }
}
#endif
