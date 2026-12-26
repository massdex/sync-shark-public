using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>Finds what Dropbox's own app was told to ignore on this PC.</summary>
internal static class DropboxIgnored
{
    // https://help.dropbox.com/sync/ignored-files: this stream holds 1 on an ignored item; Clear-Content, which ends that, leaves it empty.
    private const string Mark = ":com.dropbox.ignored";

    /// <summary>The marked items of the pair's PC folder, the outermost one of each branch.</summary>
    internal static async Task<IReadOnlyList<string>> ListAsync(PairDef pair, CancellationToken ct)
    {
        var marked = new List<string>(); var covered = new PrefixSet();
        // A folder is seen before what is in it.
        await foreach (var (seen, _) in LocalWalk.WalkAsync(pair.LocalRoot, pair.Roots!, ct))
            foreach (var item in seen)
            {
                var key = PathNames.Key(item.Path);
                if (covered.Covers(key) || !Marked(Path.Combine(pair.LocalRoot, item.Path))) continue;
                covered.Add(key); marked.Add(item.Path);
            }
        return marked;
    }

    private static bool Marked(string path)
    {
        // Nearly every item has no such stream, so a missing one is an answer here and no exception.
        using var mark = LocalNative.CreateFileW(DriveIdentity.ToExtendedWindowsPath(path + Mark), LocalNative.ReadData, (uint)(FileShare.ReadWrite | FileShare.Delete), IntPtr.Zero,
            (uint)FileMode.Open, LocalNative.NoRecallAndOpenReparsePoint | LocalNative.BackupSemantics, IntPtr.Zero);
        return !mark.IsInvalid && RandomAccess.GetLength(mark) != 0;
    }
}
