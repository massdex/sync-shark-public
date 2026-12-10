#if WINDOWS
using Microsoft.Win32.SafeHandles;
using System.Security.AccessControl;
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Act;

/// <summary>Holds ordinary directories from the volume root to the selected directory through use.</summary>
public sealed class StagePin : IDisposable
{
    private readonly Stack<SafeFileHandle> held=[];
    public StagePin(string directory) {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException(nameof(directory));
        var chain=new Stack<string>();
        for(var dir=new DirectoryInfo(directory); dir!=null; dir=dir.Parent) chain.Push(dir.FullName);
        try { foreach(var path in chain) held.Push(Open(path,true)); }
        catch { Dispose(); throw; }
    }
    public static FileStream OpenFile(string path)=>new(Open(path,false),FileAccess.Read);
    private static SafeFileHandle Open(string path,bool directory) {
        var access=directory ? FileSystemRights.ReadAttributes|FileSystemRights.Traverse : FileSystemRights.Read;
        var h=LocalNative.Open(path,(uint)access,FileShare.Read);
        try {
            var info=DriveIdentity.Basic(h);
            if(info.FileAttributes.HasFlag(FileAttributes.ReparsePoint) || info.FileAttributes.HasFlag(FileAttributes.Directory)!=directory || !directory && info.NumberOfLinks!=1) throw new InvalidDataException();
            return h;
        } catch { h.Dispose(); throw; }
    }
    public void Dispose() { while(held.TryPop(out var h)) h.Dispose(); }
}
#endif
