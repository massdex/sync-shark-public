using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>The number of a deleted item is given to a new one of the other kind, as a phone may do. That is no move: the old item goes in Dropbox and the new one is made there. The exclusion of a left-out item does not go over to the new one either.</summary>
internal static class ReusedNumberCheck
{
    public static Task Run() => Check.All([.. new Func<Task>[] { FolderAfterFile, FileAfterFolder, FolderAfterLeftOutFile, FileAfterLeftOutFolder, LeftOutFileMoves }.Select(check => new Check(check.Method.Name, check))]);

    private static async Task FolderAfterFile()
    {
        await using var f = await SyncedPair.Synced("old");
        Directory.CreateDirectory(f.At("new"));
        await Replaced(f, () => File.Delete(f.At("old")));
        await f.RequireSent(["DeleteRemote old", "CreateRemoteFolder new"], "new");
        Check.Require(await f.InDropbox("old") == null && await f.InDropbox("new") is { IsFolder: true }, "Dropbox does not hold what the PC holds");
    }

    private static async Task FileAfterFolder()
    {
        await using var f = await SyncedPair.Synced("old/");
        File.WriteAllBytes(f.At("new"), [2]);
        await Replaced(f, () => Directory.Delete(f.At("old")));
        await f.RequireSent(["DeleteRemote old", "Upload new"], "new");
        Check.Require(await f.InDropbox("old") == null && await f.InDropbox("new") is { IsFolder: false }, "Dropbox does not hold what the PC holds");
    }

    private static async Task FolderAfterLeftOutFile()
    {
        await using var f = await SyncedPair.Synced("old");
        Directory.CreateDirectory(f.At("new"));
        await Replaced(f, () => File.Delete(f.At("old")), leftOut: true);
        await RequireLeftOut(f, "CreateRemoteFolder new");
    }

    private static async Task FileAfterLeftOutFolder()
    {
        await using var f = await SyncedPair.Synced("old/");
        File.WriteAllBytes(f.At("new"), [2]);
        await Replaced(f, () => Directory.Delete(f.At("old")), leftOut: true);
        await RequireLeftOut(f, "Upload new");
    }

    private static async Task RequireLeftOut(SyncedPair f, string effect)
    {
        await f.RequireSent([effect], "old", "new");
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Single().Path == "old", "The exclusion of the deleted item went over to the new one");
    }

    // A deleted folder that is still to go in Dropbox was synced under the number a left-out file has: that file's new name stays left out.
    private static async Task LeftOutFileMoves()
    {
        await using var f = await SyncedPair.Synced("left", "gone/");
        await Numbered(f, "gone", f.Seen("left").Facts!.FileId);
        await f.Exclude("left");
        Directory.Delete(f.At("gone")); File.Move(f.At("left"), f.At("moved"));
        await f.Observe(new("gone", null), new("left", null), f.Seen("moved"));
        await f.Turns();
        await f.RequireSent(["DeleteRemote gone"], "left");
    }

    // Windows never gives a number twice, so an item is recorded under the number that another one has.
    private static async Task Numbered(SyncedPair f, string path, long number)
    {
        var before = f.Row(path)!.Local! with { FileId = number };
        await f.Observe(new LocalSeen(path, before));
        var row = f.Row(path)!;
        await f.db.Base.RecordAsync(f.pair.Id, [new(row, RecordKind.Synced, before, row.Remote, null, null, 0)], default);
    }

    private static async Task Replaced(SyncedPair f, Action delete, bool leftOut = false)
    {
        var arrived = f.Seen("new");
        await Numbered(f, "old", arrived.Facts!.FileId);
        if (leftOut) await f.Exclude("old");
        delete();
        await f.Observe(new("old", null), arrived);
        Check.Require((await f.db.Observed.MovedOutAsync(f.pair.Id, ["OLD"], default)).Count == 0, "The deletion waits for a new item of the other kind");
        await f.Turns();
    }
}
