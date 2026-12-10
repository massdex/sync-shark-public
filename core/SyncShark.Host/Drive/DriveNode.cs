#if WINDOWS
namespace SyncShark.Host;

/// <summary>All descriptors of one identity see one image. Callers serialize operations on this node only.</summary>
internal sealed class DriveNode(string path, RemoteFacts facts)
{
    internal string Path = path;
    internal RemoteFacts Facts = facts;
    internal int Opens, DeleteRequests;
    internal RemoteFacts? DeleteSelection;
    internal bool Writer, Dirty, Detached, Deleted;
    internal string? Failure, Image, Directory;
    internal bool Published => Facts.Id.Length != 0;

    internal string Load(DriveOperations ops, bool empty = false)
    {
        if (Image != null) return Image;
        Directory ??= ops.NewDirectory();
        if (Published && !empty) Image = ops.Download(Path,Facts.Rev ?? throw new IOException(Text.Get(TextKey.DriveRevisionMissing)),Directory);
        else Image=ops.Images.CreateEmpty(Directory);
        return Image;
    }

    internal void Save(DriveOperations ops)
    {
        if (!Dirty || Detached || Deleted || DeleteRequests != 0) return;
        if (Failure != null) throw new IOException(Failure); // Never replay an unconfirmed commit during cleanup.
        try {
            var committed = ops.Upload(Image!,Path,Published ? Facts.Rev ?? throw new IOException(Text.Get(TextKey.DriveExpectedRevisionMissing)) : null);
            Facts = committed; Dirty = false;
        } catch (Exception e) when (e is not OutOfMemoryException) { Failure = e.Message; throw; }
    }

    internal void Release(IDriveImages images)
    {
        if (Detached) return; // A notice owns the exact file for the remainder of its on-disk lifetime.
        images.Release(Image,Directory);
    }
}
#endif
