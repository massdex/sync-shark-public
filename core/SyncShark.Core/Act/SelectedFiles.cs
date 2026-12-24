#if WINDOWS
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>Windows file-picker targets: pin each physical directory through the operation, never follow a reparse-point substitution.</summary>
public static partial class SelectedFiles
{
    // Picker targets may include resident cloud directories; private mount paths must be ordinary directories.
    internal static void CheckPickerDirectory(SafeFileHandle h,string path) {
        if (LocalNative.Facts(h) is not {IsFolder:true,Size:>=0}) throw new ChangedUnderneathException(path);
    }

    /// <summary>Create one non-replacing child and retain its identity for inline rename.</summary>
    public static LocalFacts CreateChild(string directory,string name) {
        if(!WindowsNames.IsWindowsName(name)) throw new ArgumentException(nameof(name));
        using var parent=new DirectoryChain(directory,CheckPickerDirectory);
        var path=Path.Combine(directory,name);
        LocalWrites.CreateDirectory(path);
        return LocalStat.Read(path) is {IsFolder:true,Size:>=0} facts ? facts : throw new ChangedUnderneathException(path);
    }

    /// <summary>Rename only the just-created directory without replacing an occupied sibling.</summary>
    public static void RenameChild(string directory,string oldName,string name,LocalFacts expected) {
        if(!WindowsNames.IsWindowsName(oldName) || !WindowsNames.IsWindowsName(name)) throw new ArgumentException(nameof(name));
        using var parent=new DirectoryChain(directory,CheckPickerDirectory);
        using var child=LocalWrites.Hold(Path.Combine(directory,oldName),LocalNative.ReadAttributes|LocalNative.DeleteAccess,expected);
        NativeWrites.Rename(child,parent.Last,name);
    }

    /// <summary>Publish only a completed fill, beside rather than over any existing file.</summary>
    public static async Task<string> Export(string directory,string name,Func<FileStream,Task> fill,CancellationToken ct)
    {
        if(!WindowsNames.IsWindowsName(name) || StageNames.IsStage(name)) throw new ArgumentException(Text.Get(TextKey.RequestFailed));
        using var parent=new DirectoryChain(directory,CheckPickerDirectory);
        using var stage=new DownloadStage(StageNames.ForExport(directory),FileAccess.Write);
        await fill(stage.File);
        ct.ThrowIfCancellationRequested();
        // User-visible collision suffix; keep the selected extension last.
        const string numberedLeaf="{0} ({1}){2}";
        var ext=Path.GetExtension(name);
        var stem=Path.GetFileNameWithoutExtension(name);
        for(int n=1;;n=checked(n+1)) {
            var leaf=n==1?name:string.Format(System.Globalization.CultureInfo.CurrentCulture,numberedLeaf,stem,n,ext);
            ct.ThrowIfCancellationRequested();
            try
            {
                stage.Publish(parent.Last,leaf);
                return Path.Combine(directory,leaf);
            }
            catch(IOException e) when((e.HResult & ushort.MaxValue) is LocalErrors.ErrorFileExists or LocalErrors.ErrorAlreadyExists) { }
        }
    }

    internal static LocalReadStream Source(string path, out long size)
    {
        if (LocalStat.Read(path) is not { IsFolder:false, Size:>=0 } facts)
            throw new InvalidDataException();
        size = facts.Size;
        return LocalWrites.SourceFile(path,facts);
    }

    /// <summary>Hold the directory while enumerating and the version while uploading. A failed parent never schedules children.</summary>
    // One function: the walk holds each folder while its children are read, and one pending batch and one delivery failure cover the whole walk.
    public static async Task Upload(string source,string to,string? rev,IRemoteWriter writer,
        Func<string,string,WriteResult,Task> settled,Func<Exception,string> wording,CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(source)) throw new ArgumentException(nameof(source));
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        using var parents=new DirectoryChain(Path.GetDirectoryName(full) ?? throw new ArgumentException(Text.Get(TextKey.RequestFailed)),CheckPickerDirectory);
        var pending=new List<UploadItem>();
        Exception? delivery = null;
        async Task Deliver(string path,string destination,WriteResult result) {
            try
            {
                await settled(path,destination,result);
            }
            catch(Exception error)
            {
                delivery ??= error;
                throw;
            }
        }
        try
        {
            await Visit(full,to,rev);
            await Flush();
        }
        finally {foreach(var item in pending)item.Content.Dispose();}
        Task Flush() => pending.Count == 0 ? Task.CompletedTask : FlushUploads(pending, writer, Deliver, () => delivery, wording, ct);
        async Task Visit(string path,string destination,string? expectedRev) {
            ct.ThrowIfCancellationRequested();
            try {
                var facts=LocalStat.Read(path) ?? throw new FileNotFoundException(Text.Get(TextKey.RequestFailed),path);
                if(facts.Size<0)throw new ChangedUnderneathException(path);
                if(!facts.IsFolder) {
                    var read=LocalWrites.SourceFile(path,facts);
                    pending.Add(new(read,destination,expectedRev,facts,path));
                    if(pending.Count==writer.UploadBatchMaximum)await Flush();
                    return;
                }
                await Flush();
                if(expectedRev!=null)throw new ArgumentException(Text.Get(TextKey.RequestFailed));
                using var folder=LocalWrites.Hold(path,LocalNative.ReadAttributes|LocalNative.Traverse,facts,FileShare.ReadWrite);
                var created=await Actor.CreateFolderAsync(writer,destination,ct);
                await Deliver(path,destination,created);
                if(created.Outcome!=Outcome.Done)return;
                foreach(var child in LocalChildren.In(path)) await Visit(child.FullName,PathNames.Child(destination,child.Name),null);
            } catch(Exception e) when(e != delivery && (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException or ArgumentException)) {
                await Deliver(path,destination,new(Outcome.Permanent,null,wording(e),null));
            }
        }
    }

    private static async Task FlushUploads(List<UploadItem> pending, IRemoteWriter writer,
        Func<string, string, WriteResult, Task> deliver, Func<Exception?> deliveryError, Func<Exception, string> wording, CancellationToken ct)
    {
        var group = pending.ToArray();
        pending.Clear();
        try {
            var result = await writer.UploadAsync(group, ct);
            for (int i = 0; i < group.Length; i++) {
                var reply = result.Count == group.Length ? result[i] : new WriteResult(Outcome.Lost, null, null, null);
                // A read that failed here explains a refused upload; it never turns an unknown one into a failure.
                if (reply.Outcome is Outcome.Permanent or Outcome.Transient && reply != WriteResult.Cancelled && ((LocalReadStream)group[i].Content).Failure is {} unread)
                    reply = new(Outcome.Permanent, null, wording(unread), null);
                try { await deliver(group[i].LocalRelativePath!, group[i].RemotePath, reply); }
                catch (Exception error) when (error == deliveryError()) { /* Finish reporting the settled group. */ }
            }
            if (deliveryError() is {} failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        } finally {
            foreach (var item in group) item.Content.Dispose();
        }
    }
}
#endif
