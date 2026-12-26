using SyncShark.Cli.Shared.Api;
namespace SyncShark.DriveMount;

/// <summary>All descriptors of one identity see one image. Callers serialize operations on this node only.</summary>
internal sealed class DriveNode(string path, ItemMetadata facts)
{
    internal string Path = path;
    internal ItemMetadata Facts = facts;
    internal int Opens, DeleteRequests;
    internal ItemMetadata? DeleteSelection;
    internal bool Writer, Dirty, Detached, Deleted, PathUnknown;
    internal string CurrentPath(DriveOperations ops) {
        if(PathUnknown) {
            var now=ops.StatId(Facts.Id);
            Path=now.Path;
            PathUnknown=false;
            // Dropbox gives a moved file a new revision; other contents, or contents nobody can compare, are someone else's version.
            if(now.IsFolder || now.Hash!=null && now.Hash==Facts.Hash) Adopt(now);
        }
        return Path;
    }
    /// <summary>Before a move: the row of a listing names the revision without its contents, and only the contents tell the file again afterwards.</summary>
    internal void Identify(DriveOperations ops) {
        if(Facts.IsFolder || Facts.Hash!=null) return;
        var now=ops.StatId(Facts.Id);
        if(now.Rev==Facts.Rev) Adopt(now);
    }
    private void Adopt(ItemMetadata now) {
        if(DeleteSelection==Facts) DeleteSelection=now;
        Facts=now;
    }
    internal string? Failure, Image, Directory;
    internal bool Published => Facts.Id.Length != 0;

    internal string Load(DriveOperations ops, bool empty = false)
    {
        if (Image != null) return Image;
        Directory ??= ops.NewDirectory();
        if (Published && !empty) Image = ops.Download(CurrentPath(ops),Facts.Rev ?? throw new IOException(Text.Get(TextKey.DriveRevisionMissing)),Directory);
        else Image=CreateEmpty(Directory);
        return Image;
    }

    private static string CreateEmpty(string directory) {
        var file=System.IO.Path.Combine(directory,"image");
        using var stream=File.Open(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        return file;
    }
    internal void Save(DriveOperations ops)
    {
        if (!Dirty || Detached || Deleted || DeleteRequests != 0) return;
        if (Failure != null) throw new IOException(Failure); // Never replay an unconfirmed commit during cleanup.
        try {
            var committed = ops.Upload(Image!,CurrentPath(ops),Published ? Facts.Rev ?? throw new IOException(Text.Get(TextKey.DriveExpectedRevisionMissing)) : null);
            Facts = committed;
            Dirty = false;
            Cli.Shared.LogFiles.Result(nameof(Save),ApiResult.Ok,Path);
        } catch (Exception e) when (e is not OutOfMemoryException) {
            Failure = e.Message;
            Cli.Shared.LogFiles.App.Result(nameof(Save),e.GetType().Name,Path,error:e);
            throw;
        }
    }

    internal void Release()
    {
        if (Detached) return; // A notice owns the exact file for the remainder of its on-disk lifetime.
        if(Image==null && Directory==null) return;
        try {
            if(Image!=null) File.Delete(Image);
            if(Directory!=null) {
                System.IO.Directory.Delete(Directory);
                System.IO.Directory.Delete(System.IO.Path.GetDirectoryName(Directory)!);
            }
            Image=Directory=null;
            Cli.Shared.LogFiles.Result(nameof(Release),ApiResult.Ok,Path);
        } catch(Exception error) {
            Cli.Shared.LogFiles.App.Result(nameof(Release),error.GetType().Name,Path,error:error);
            throw;
        }
    }
}
