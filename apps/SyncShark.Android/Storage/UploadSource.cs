#nullable enable
using System;
using System.IO;
using Android.Systems;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Checks the open file and its directory entry before and after the shared upload reader consumes it.</summary>
internal static class UploadSource
{
    // This path names the open description even after another app replaces its directory entry.
    internal static string DescriptorPath(FileStream file) => $"/proc/self/fd/{file.SafeFileHandle.DangerousGetHandle()}";

    internal static LocalReadStream Open(string full, LocalFacts? expected, Action checkPath)
    {
        if (expected is not { IsFolder: false, Size: >= 0 }) throw new ChangedUnderneathException(full);
        checkPath();
        var file = File.OpenRead(full);
        try
        {
            var descriptor = DescriptorPath(file);
            var before = Stamp(descriptor);
            void Verify()
            {
                checkPath();
                if (Stamp(descriptor) != before || Stamp(full) != before) throw new ChangedUnderneathException(full);
            }
            Verify();
            if (before.Inode != expected.FileId || before.Size != expected.Size ||
                LocalInventory.MtimeTicks(before.Modified, before.ModifiedNs) != expected.MtimeTicks)
                throw new ChangedUnderneathException(full);
            return new LocalReadStream(file, Verify);
        }
        catch { file.Dispose(); throw; }
    }

    internal static (long Device, long Inode, long Size, long Modified, long ModifiedNs, long Changed, long ChangedNs) Stamp(string path)
    {
        using var stat = Os.Stat(path)!;
        using var modified = stat.StMtim!;
        using var changed = stat.StCtim!;
        return (stat.StDev, stat.StIno, stat.StSize, modified.TvSec, modified.TvNsec, changed.TvSec, changed.TvNsec);
    }
}
