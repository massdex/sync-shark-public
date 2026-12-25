using System;
using System.IO;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Checks the open file and its directory entry before and after the shared upload reader consumes it.</summary>
internal static class UploadSource
{
    internal static LocalReadStream Open(string full, LocalFacts? expected, Action checkPath, IDisposable? proof = null)
    {
        if (expected is not { IsFolder: false, Size: >= 0 }) throw new ChangedUnderneathException(full);
        checkPath();
        var file = File.OpenRead(full);
        try
        {
            var opened = file.SafeFileHandle;
            var before = StatxMetadata.Stamp(opened, full);
            void Verify()
            {
                checkPath();
                if (StatxMetadata.Stamp(opened, full) != before || StatxMetadata.Stamp(full) != before) throw new ChangedUnderneathException(full);
            }
            Verify();
            if (before.Inode != expected.FileId || before.Size != expected.Size ||
                LocalInventory.MtimeTicks(before.Modified, before.ModifiedNs) != expected.MtimeTicks)
                throw new ChangedUnderneathException(full);
            return new LocalReadStream(file, Verify, proof, (full, LocalInventory.MtimeTicks(before.Changed, before.ChangedNs)));
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>A file that another app opened for this one has no path to compare. Now and at its end it must be the given version, so a file that was
    /// exchanged since then is refused.</summary>
    internal static LocalReadStream Open(FileStream file, string name,
        (long Device, long Inode, long Size, long Modified, long ModifiedNs, long Changed, long ChangedNs) version)
    {
        try
        {
            var opened = file.SafeFileHandle;
            void Verify()
            {
                if (StatxMetadata.Stamp(opened, name) != version) throw new ChangedUnderneathException(name);
            }
            Verify();
            return new LocalReadStream(file, Verify);
        }
        catch { file.Dispose(); throw; }
    }
}
