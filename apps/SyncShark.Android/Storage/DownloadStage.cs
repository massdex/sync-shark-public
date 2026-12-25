using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>A new hidden file that a download fills. It is known by its version, not by its name: another program can change it or put another file in
/// its place, and that file is then neither published nor deleted.</summary>
internal sealed class DownloadStage : IDisposable
{
    private readonly string path, item, folder;
    private readonly (long Device, long Inode) identity;
    private readonly FileStream file;
    // Asking the stream for its handle writes what it still buffers. Taken before the first write, the handle shows the stage as it is.
    private readonly SafeFileHandle handle;
    private (long Device, long Inode, long Size, long Modified, long ModifiedNs, long Changed, long ChangedNs)? written;
    private bool published;

    /// <summary>Creates the stage at a free path. It is published into the folder, which must stay the one with this identity; an error names the item.</summary>
    internal DownloadStage(string path, string item, string folder, (long Device, long Inode) identity)
    {
        (this.path, this.item, this.folder, this.identity) = (path, item, folder, identity);
        file = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        handle = file.SafeFileHandle;
    }

    /// <summary>Writes the whole content and returns the version it made, the only one that is ever published. The writer flushes what it wrote.</summary>
    internal async Task<(long Device, long Inode, long Size, long Modified, long ModifiedNs, long Changed, long ChangedNs)> Fill(Func<FileStream, Task> write)
    {
        await write(file);
        var whole = StatxMetadata.Stamp(handle, path);
        written = whole;
        return whole;
    }

    /// <summary>Directly before a move: the folder and the written version must still be there.</summary>
    internal void Check()
    {
        if (StatxMetadata.Identity(folder) != identity || StatxMetadata.Stamp(path) != written) throw new ChangedUnderneathException(item);
    }

    /// <summary>Moves the checked stage to a free path.</summary>
    internal void Publish(string target)
    {
        LocalWrites.MoveFree(path, target);
        published = true;
    }

    /// <summary>Checks the stage and publishes it; false only when an item stands at the target. The system gives one error for a taken name and for one
    /// that vanished with its folder, so the target itself is asked.</summary>
    internal bool TryPublish(string target)
    {
        Check();
        try { Publish(target); }
        catch (ChangedUnderneathException) when (StatxMetadata.TryRead(target, out _)) { return false; }
        return true;
    }

    /// <summary>Deletes the stage unless it was published or is no longer the version written here.</summary>
    public void Dispose()
    {
        try
        {
            if (!published && File.Exists(path) && StatxMetadata.Stamp(path) == (written ?? StatxMetadata.Stamp(handle, path))) File.Delete(path);
        }
        finally { file.Dispose(); }
    }
}
