#nullable enable
using System;
using System.IO;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Checks the open file and its directory entry before and after the shared upload reader consumes it.</summary>
internal static class UploadSource
{
    internal static LocalReadStream Open(string full, LocalFacts? expected, Action checkPath)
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
            return new LocalReadStream(file, Verify);
        }
        catch { file.Dispose(); throw; }
    }
}
