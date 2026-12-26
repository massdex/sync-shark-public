using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>Uploads what the user picked, a file or a folder with all it holds; the device reads and holds the items.</summary>
internal static class SelectedUpload
{
    /// <summary>Hold the directory until its files are sent, and each file only while its bytes are read. A failed parent never schedules children.</summary>
    // One function: the walk holds each folder while its children are read, and one pending batch and one delivery failure cover the whole walk.
    internal static async Task Run(ISelectedFiles files,string source,string to,string? rev,IRemoteWriter writer,
        Func<string,string,WriteResult,Task> settled,Func<Exception,string> wording,CancellationToken ct)
    {
        var full=files.Source(source) ?? throw new ArgumentException(nameof(source));
        using var parents=files.Hold(Path.GetDirectoryName(full) ?? throw new ArgumentException(Text.Get(TextKey.RequestFailed)));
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
        finally
        {
            foreach(var item in pending) item.Content.Dispose(); // Read, but never handed to the writer.
        }
        Task Flush() => pending.Count == 0 ? Task.CompletedTask : FlushUploads(pending, writer, Deliver, () => delivery, wording, ct);
        async Task Visit(string path,string destination,string? expectedRev) {
            ct.ThrowIfCancellationRequested();
            try {
                var (facts,body)=await files.Read(path,ct) ?? throw new FileNotFoundException(Text.Get(TextKey.RequestFailed),path);
                if(facts.Size<0)throw new ChangedUnderneathException(path);
                if(body!=null) {
                    pending.Add(new(body,destination,expectedRev,facts,path));
                    if(pending.Count==writer.UploadBatchMaximum)await Flush();
                    return;
                }
                await Flush();
                if(expectedRev!=null)throw new ArgumentException(Text.Get(TextKey.RequestFailed));
                using var folder=files.Hold(path,facts);
                var created=await AccountActions.CreateFolderAsync(writer,destination,ct);
                await Deliver(path,destination,created);
                if(created.Outcome!=Outcome.Done)return;
                foreach(var child in LocalChildren.In(path)) await Visit(child.FullName,PathNames.Child(destination,child.Name),null);
                await Flush(); // Its files are opened by path when they are sent, so the folder is held until then.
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
