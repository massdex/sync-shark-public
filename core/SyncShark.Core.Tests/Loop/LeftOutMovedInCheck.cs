using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Harness;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A left-out file is moved into a folder while the turn that takes this folder away already runs: once the move is stored, the file stays. The bin takes the folder whole, or item by item as on a phone.</summary>
internal static class LeftOutMovedInCheck
{
    private const string Folder = "D", Other = Folder + "/a", Inside = Folder + "/x", Outside = "x";
    // From the statement that asks what Dropbox moved out of a folder, just before the folder is looked at.
    private const string LookStatement = "u.remote_id=item.base_remote_id";
    private static readonly byte[] FromDropbox = [9, 9];

    public static Task Run() => Check.All([.. from leftOut in new[] { true, false } from apart in new[] { false, true }
        from course in new Func<bool, bool, Task>[] { FileTakesTheName, DeletedInDropbox }
        select new Check($"{course.Method.Name}, left out {leftOut}, bin takes folders apart {apart}", () => course(leftOut, apart))]);

    // The move is stored while the file of Dropbox that takes the folder's name comes down. The control case has no left-out file.
    // Noticed: a product that asks the rules of the turn puts the only copy of the file into the bin and Dropbox's file in the folder's place.
    private static async Task FileTakesTheName(bool leftOut, bool apart)
    {
        await using var f = await SyncedPair.Synced(Content, [Other]);
        if (leftOut) { File.WriteAllBytes(f.At(Outside), Content(Inside)); await f.Exclude(Outside); await f.Observe(f.Seen(Outside)); }
        f.cloud.User.Delete("/Parent/" + Folder); var sent = f.cloud.User.Create("/Parent/" + Folder, FromDropbox); await f.ObserveDropbox();
        var reached = false;
        f.cloud.DuringDownload = () => { f.cloud.DuringDownload = null; if (leftOut) Meanwhile(() => Moved(f, Outside, Inside)); reached = true; };
        await Settled(f, apart, () => reached);
        if (leftOut) { RequireStays(f); Check.Require(f.Row(Folder)?.LastError == nameof(TextKey.FailKindDiffers), "The notice of the folder is " + f.Row(Folder)?.LastError); }
        else Check.Require(File.Exists(f.At(Folder)) && File.ReadAllBytes(f.At(Folder)).SequenceEqual(FromDropbox), "Dropbox's file did not take the folder's place: " + f.Row(Folder));
        RequireInBin(f, Other);
        var there = await f.InDropbox(Folder);
        Check.Require(there?.Id == sent.Id && there.Rev == sent.Rev && await f.InDropbox(Inside) == null, $"Dropbox no longer has its own file, or got the left-out one: {there}");
    }

    // The folder is deleted in Dropbox. While it is about to go here, its file is moved out, left out there, and moved back, so it is again as it was synced.
    // The control case has the same moves without the exclusion. Noticed: a product that asks the rules of the turn for the whole folder puts it into the
    // bin with the file; one that asks them only for the items in it puts the file there by itself.
    private static async Task DeletedInDropbox(bool leftOut, bool apart)
    {
        Action? look = null;
        await SqlTrace.TraceOpened(sql => { if (sql.Contains(LookStatement, StringComparison.Ordinal)) Interlocked.Exchange(ref look, null)?.Invoke(); }, async () =>
        {
            await using var f = await SyncedPair.Synced(Content, [Other, Inside]);
            f.cloud.User.Delete("/Parent/" + Folder); await f.ObserveDropbox();
            var reached = false;
            Volatile.Write(ref look, () =>
            {
                Meanwhile(async () => { await Moved(f, Inside, Outside); if (leftOut) await f.Exclude(Outside); await Moved(f, Outside, Inside); });
                reached = true;
            });
            await Settled(f, apart, () => reached);
            // The folder stays for the left-out file, so it is in Dropbox again, and empty there.
            var there = await f.InDropbox(Folder);
            Check.Require((leftOut ? there is { IsFolder: true } : there == null) && await f.InDropbox(Inside) == null && await f.InDropbox(Other) == null, $"Dropbox has something else: {there}");
            if (leftOut) { RequireStays(f); RequireInBin(f, Other); return; }
            Check.Require(!Path.Exists(f.At(Folder)) && f.Row(Folder) == null, "The deleted folder stayed: " + f.Row(Folder));
            RequireInBin(f, Other, Inside);
        });
    }

    private static byte[] Content(string path) => System.Text.Encoding.UTF8.GetBytes(path);

    // What the user does while the turn waits for it.
    private static void Meanwhile(Func<Task> change) => Task.Run(change).GetAwaiter().GetResult();

    private static Task Moved(SyncedPair f, string from, string to)
    {
        File.Move(f.At(from), f.At(to));
        return f.Observe(f.Seen(from), f.Seen(to));
    }

    // The pair's own loop runs until the synced file of the folder has gone and the folder is on both sides or on none.
    private static Task Settled(SyncedPair f, bool apart, Func<bool> reached) {
        var other=f.At(Other);
        return StopDuringDownloadsCheck.Session(f, f.cloud, apart ? new BinInOtherStorage(f.pc.Files) : f.pc.Files, new(), (loop, running, ended) => RepairChecks.Until("the pair settled",
            Task.CompletedTask, running, ended, () => reached() && !File.Exists(other) && f.Row(Folder) is not { Remote: null } && RepairChecks.Quiet(loop, f.db, f.pair, ended)));
    }

    private static void RequireStays(SyncedPair f)
    {
        Check.Require(File.Exists(f.At(Inside)) && File.ReadAllBytes(f.At(Inside)).SequenceEqual(Content(Inside)), "The left-out file is gone from its folder: " + f.Row(Inside));
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual([Inside]), "The fixture's exclusion did not move along with its file");
    }

    private static void RequireInBin(SyncedPair f, params string[] files) => TreeCompare.Multiset(files.Select(file => VersionLedger.Id(Content(file))),
        new RecycleBinReader().RecoveredVersions(f.pc.OwnBin), "The bin does not hold exactly " + string.Join(", ", files));
}
