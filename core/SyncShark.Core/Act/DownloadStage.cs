#if WINDOWS
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>An exclusive new stage, removed by its held handle unless published by rename.</summary>
internal sealed class DownloadStage : IDisposable
{
    internal FileStream File { get; }
    internal SafeFileHandle Handle => File.SafeFileHandle;
    private bool published;

    internal DownloadStage(string path, FileAccess access)
    {
        var rights = LocalNative.DeleteAccess | LocalNative.WriteData |
            (access == FileAccess.ReadWrite ? LocalNative.ReadData : LocalNative.ReadAttributes);
        var handle = NativeWrites.Open(path, rights, FileShare.None, create: true);
        try { File = new FileStream(handle, access); }
        catch
        {
            try
            {
                NativeWrites.Discard(handle);
            }
            finally
            {
                handle.Dispose();
            }
            throw;
        }
    }

    internal void Publish(SafeFileHandle parent, string name)
    {
        NativeWrites.Rename(Handle, parent, name);
        published = true;
    }

    public void Dispose()
    {
        try { if (!published) NativeWrites.Discard(Handle); }
        finally { File.Dispose(); }
    }
}
#endif
