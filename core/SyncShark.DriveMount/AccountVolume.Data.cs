using System.ComponentModel;
using System.Runtime.InteropServices;
using SyncShark.Cli.Shared.Api;
using Info = Fsp.Interop.FileInfo;

namespace SyncShark.DriveMount;

internal sealed partial class AccountVolume
{
    private static bool MayWrite(DriveNode n,object descriptor) => ((DriveHandle)descriptor).Writable && !n.Detached && !n.Deleted && n.Failure == null;
    public override int Read(object node,object desc,IntPtr buffer,ulong offset,uint length,out uint transferred)
    {
        using var op=Enter();
        transferred=0;
        if(length==0) return STATUS_SUCCESS;
        var n=(DriveNode)node;
        lock(n) {
            using var stream=File.OpenRead(n.Load(ops));
            if(offset>=(ulong)stream.Length) return STATUS_END_OF_FILE;
            stream.Position=(long)offset;
            var bytes=System.Buffers.ArrayPool<byte>.Shared.Rent(checked((int)length));
            try {
                int count=stream.Read(bytes,0,(int)length);
                Marshal.Copy(bytes,0,buffer,count);
                transferred=(uint)count;
                return STATUS_SUCCESS;
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(bytes); }
        }
    }
    public override int Write(object node,object desc,IntPtr buffer,ulong offset,uint length,bool append,bool constrained,out uint transferred,out Info info)
    {
        using var op=Enter();
        transferred=0;
        info=default;
        var n=(DriveNode)node;
        lock(n) {
            if(!MayWrite(n,desc)) return STATUS_ACCESS_DENIED;
            using var stream=File.Open(n.Load(ops),FileMode.Open,FileAccess.Write,FileShare.Read);
            const ulong emptyLength=0; // Constrained writes past EOF transfer nothing.
            long start=append ? stream.Length : checked((long)offset);
            int count=checked((int)(constrained ? Math.Min(length,start>=stream.Length ? emptyLength : (ulong)(stream.Length-start)) : length));
            if(count!=0) {
                var bytes=System.Buffers.ArrayPool<byte>.Shared.Rent(count);
                try {
                    Marshal.Copy(buffer,bytes,0,count);
                    stream.Position=start;
                    n.Dirty=true;
                    stream.Write(bytes,0,count);
                    stream.Flush();
                    transferred=(uint)count;
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(bytes); }
            }
            info=Describe(n);
            return STATUS_SUCCESS;
        }
    }
    public override int Overwrite(object node,object desc,uint attrs,bool replaceAttrs,ulong allocation,out Info info) => SetFileSize(node,desc,0,false,out info);
    public override int SetFileSize(object node,object desc,ulong size,bool allocation,out Info info) {
        using var op=Enter();
        info=default;
        var n=(DriveNode)node;
        lock(n) {
            if(!MayWrite(n,desc)) return STATUS_ACCESS_DENIED;
            if(!allocation || size<Describe(n).FileSize) {
                using var stream=File.Open(n.Load(ops,size==0),FileMode.Open,FileAccess.Write,FileShare.Read);
                stream.SetLength(checked((long)size));
                n.Dirty=true;
            }
            info=Describe(n);
            return STATUS_SUCCESS;
        }
    }
    public override int SetBasicInfo(object node,object desc,uint attrs,ulong creation,ulong access,ulong write,ulong change,out Info info) {
        using var op=Enter();
        var n=(DriveNode)node;
        lock(n) {
            info=Describe(n);
            if ((attrs!=uint.MaxValue && attrs!=info.FileAttributes) || creation!=0 || access!=0 || change!=0) return STATUS_NOT_SUPPORTED;
            if(write!=0 && write!=info.LastWriteTime) {
                if(!n.Dirty || !MayWrite(n,desc)) return STATUS_NOT_SUPPORTED;
                File.SetLastWriteTimeUtc(n.Image!,DateTime.FromFileTimeUtc(checked((long)write)));
                info=Describe(n);
            }
            return STATUS_SUCCESS;
        }
    }
    private void Save(DriveNode n) {
        n.Save(ops);
        if(n.Published && !n.Detached && !n.Deleted) lock(names) ids[n.Facts.Id]=n;
    }
    public override int Flush(object node,object desc,out Info info) {
        using var op=Enter();
        info=default;
        if(node==null) {
            Exception? first=null;
            foreach(var item in Snapshot()) lock(item) {
                try { Save(item); }
                catch(Exception e) when(e is not OutOfMemoryException) { first??=e; }
            }
            if(first!=null) return ExceptionHandler(first);
        } else {
            var n=(DriveNode)node;
            lock(n) {
                Save(n);
                info=Describe(n);
            }
        }
        return STATUS_SUCCESS;
    }
    private async IAsyncEnumerable<ItemMetadata> Entries(DriveNode folder,DriveHandle desc) {
        var path=folder.CurrentPath(ops);
        var pending=Pending(path);
        await foreach(var entry in directory.Read(path,folder.Facts,desc,listings.Token)) {
            pending.Remove(PathNames.Name(entry.Path));
            yield return entry;
        }
        foreach(var n in pending.Values) yield return n.Facts with {Path=n.Path,Size=checked((long)Describe(n).FileSize)};
    }
    private Dictionary<string,DriveNode> Pending(string path) {
        var pending=new Dictionary<string,DriveNode>(PathNames.Comparer);
        lock(names) {
            foreach(var (child,n) in names)
                if(!n.Published && child.Length!=0 && PathNames.Same(PathNames.Parent(child),path))
                    pending.Add(PathNames.Name(child),n);
        }
        return pending;
    }
    private const int DirectoryNotEmpty=145; // ERROR_DIR_NOT_EMPTY, winerror.h
    // WinFsp leaves this check to the file system; Windows programs rely on the refusal. The folder is deleted by its ID, so ask for it
    // where it is now, and never a listing kept from before.
    private int AdmitDelete(DriveNode n) {
        if(!n.Facts.IsFolder) return STATUS_SUCCESS;
        try {
            var path=ops.StatId(n.Facts.Id).Path;
            if(Pending(path).Count!=0 || ops.Children(path,_=>{},listings.Token).ToBlockingEnumerable().Any()) throw new Win32Exception(DirectoryNotEmpty);
            return STATUS_SUCCESS;
        } catch(Exception e) when(e is not OutOfMemoryException) {
            Cli.Shared.LogFiles.App.Result(nameof(SetDelete),e.GetType().Name,n.Path,error:e);
            return ExceptionHandler(e);
        }
    }
    public override bool ReadDirectoryEntry(object node,object descriptor,string pattern,string marker,ref object context,out string name,out Info info) {
        using var op=Enter();
        var folder=(DriveNode)node;
        var desc=(DriveHandle)descriptor;
        bool Exists(string name) {
            var path=PathNames.Child(folder.CurrentPath(ops),name);
            lock(names) if(names.GetValueOrDefault(path) is {Published:false}) return true;
            try {
                _=directory.Lookup(path) ?? ops.Stat(path);
                return true;
            }
            catch(FileNotFoundException) { return false; }
        }
        lock(desc) {
            var entry=desc.Next(marker,context==null,()=>Entries(folder,desc),Exists);
            context=desc;
            name=null!;
            info=default;
            if(entry==null) return false;
            name=PathNames.Name(entry.Path);
            info=Describe(new(entry.Path,entry));
            return true;
        }
    }
    public override int Rename(object node,object desc,string name,string newName,bool replace) {
        using var op=Enter();
        var n=(DriveNode)node;
        var path=Relative(newName);
        if(path.Length==0 || n.Path.Length==0) return STATUS_ACCESS_DENIED;
        DriveNode? target;
        lock(names) target=names.GetValueOrDefault(path);
        lock(n) {
            if(n.Detached || n.Deleted || n.Failure!=null) return STATUS_ACCESS_DENIED;
            if(replace && target!=n) {
                if(target==null) {
                    try { target=Lookup(path); } catch(FileNotFoundException) { }
                }
                if(target!=null) return Replace(n,target,path);
            }
            if(target!=null && target!=n) return STATUS_OBJECT_NAME_COLLISION;
            var parent=ops.Stat(PathNames.Parent(path));
            if(!parent.IsFolder) return STATUS_NOT_A_DIRECTORY;
            if(n.Published) {
                ops.Move(n,path,parent);
                lock(names) {
                    names.Remove(n.Path);
                    n.PathUnknown=true;
                }
                return STATUS_SUCCESS;
            }
            else {
                try {
                    ops.Stat(path);
                    return STATUS_OBJECT_NAME_COLLISION;
                } catch(FileNotFoundException) { }
            }
            lock(names) {
                names.Remove(n.Path);
                n.Path=path;
                names[path]=n;
            }
            return STATUS_SUCCESS;
        }
    }
    // Under the lock of n: the target takes the source's bytes at its own revision, then the source goes.
    private int Replace(DriveNode n,DriveNode target,string path) {
        if(!Monitor.TryEnter(target)) return STATUS_SHARING_VIOLATION;
        try {
            if(target.Writer || target.Dirty || target.Detached || target.Deleted || target.Facts.IsFolder || n.Facts.IsFolder || target.Facts.Rev is not {} rev) return STATUS_SHARING_VIOLATION;
            var image=n.Load(ops);
            ItemMetadata updated;
            try { updated=ops.Upload(image,path,rev); }
            catch(Exception e) when(e is not OutOfMemoryException) {
                Detach(n,path,e.Message);
                throw;
            }
            n.Dirty=false;
            target.Facts=updated;
            if(target.Image!=null) {
                // Its existing readers must see the committed bytes on their next read.
                var stale=target.Image;
                target.Image=null;
                try { File.Delete(stale); }
                catch(IOException e) { Cli.Shared.LogFiles.App.Result(nameof(Rename),e.GetType().Name,path,error:e); }
            }
            if(n.Published) {
                try { ops.Delete(n.CurrentPath(ops),n.Facts); }
                catch(Exception e) when(e is not OutOfMemoryException) {
                    n.Failure=e.Message;
                    throw;
                }
            }
            n.Deleted=true;
            Forget(n);
            return STATUS_SUCCESS;
        } finally { Monitor.Exit(target); }
    }
}
