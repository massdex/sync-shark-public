using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder or a left-out item that cannot be read stays the item it was: each check looks at what is sent because of it.</summary>
internal static class UnreadIdentityCheck
{
    private const string File = "A/f";

    public static Task Run() => Check.All([.. new Func<Task>[] { ReadableAgain, NeverSynced, ReplacedWhileUnread, MadeWhileUnread, ReplacementListed, ReplacedBelowUnread, ReplacedBelowUnreadReported, ExclusionFollows, UnnumberedFolder, ExclusionLeavesUnread,
        ExclusionNeedsArrival, ExclusionStays, NewItemUnderOldName, TickStays, SkippedThenDeleted, UnreadableThenDeleted, UnreadIsNoNewName, MissedReadOnce }.Select(check => new Check(check.Method.Name, check))]);

    // Access to a synced folder is denied and allowed again, and nothing in it changed.
    private static async Task ReadableAgain()
    {
        await using var f = await SyncedPair.Synced(File);
        await DeniedMeanwhile(f, async observed =>
        {
            await observed(); await f.Turns();
            Check.Require(f.Row("A")!.Local is { Size: -1 }, "The denied folder was not observed as unread");
        });
        await f.RequireSent([], File);
        Check.Require(f.Row(File)!.Local != null, "A file in a folder that can be read again counts as gone");
    }

    // The folder cannot be read while this runs; then it can, and its next change is looked at.
    private static Task DeniedMeanwhile(SyncedPair f, Func<Func<Task>, Task> meanwhile) => f.Journal(async observed =>
    {
        await f.Denied("A", TestDoubles.AclFixture.MetadataAccess, () => meanwhile(observed));
        await observed(); await f.Turns();
    });

    // Without a last sync nothing says that another folder took the place.
    private static async Task NeverSynced()
    {
        await using var f = await SyncedPair.Synced();
        await f.Observe(new("A", LocalFacts.Unread(true)), new(File, new(false, 7, 1, 1)));
        await f.Observe(new LocalSeen("A", new(true, 8, 0, 0)));
        Check.Require(f.Row(File)!.Local != null, "A file in a folder that was never synced counts as gone");
    }

    // Another folder took the place while the old one was unread: the old files are gone.
    private static async Task ReplacedWhileUnread()
    {
        await using var f = await SyncedPair.Synced(File);
        await f.Observe(new LocalSeen("A", LocalFacts.Unread(true)));
        Directory.Move(f.At("A"), f.pc.At("aside")); Directory.CreateDirectory(f.At("A"));
        await f.Observe(f.Seen("A"));
        await f.Turns();
        await f.RequireSent(["DeleteRemote " + File], "A");
    }

    // The folder is listed at its next change, so a file made in it meanwhile is not missed.
    private static async Task MadeWhileUnread()
    {
        await using var f = await SyncedPair.Synced(File);
        await DeniedMeanwhile(f, async observed => { await observed(); System.IO.File.WriteAllBytes(f.At("A/made"), [2]); await observed(); await f.Turns(); });
        await f.RequireSent(["Upload A/made"], File);
    }

    // A folder stored as unread without its number was replaced by another one, which is listed at its next change: what the listing finds stays,
    // and what only the old folder held goes.
    private static async Task ReplacementListed()
    {
        await using var f = await SyncedPair.Synced(File, "A/gone");
        Directory.Move(f.At("A"), f.pc.At("aside")); Directory.CreateDirectory(f.At("A"));
        System.IO.File.WriteAllBytes(f.At(File), [1]); System.IO.File.WriteAllBytes(f.At("A/made"), [2]);
        await f.Observe(new LocalSeen("A", LocalFacts.Unread(true)));
        await f.Journal(async observed =>
        {
            System.IO.File.SetAttributes(f.At("A"), FileAttributes.Directory | FileAttributes.NotContentIndexed);
            await observed(); await f.Turns();
        });
        await f.RequireSent(["Upload A/made", "DeleteRemote A/gone"], File);
    }

    // In a folder that cannot be read a subfolder is replaced by another one with the same file in it: nothing is deleted.
    private static async Task ReplacedBelowUnread()
    {
        await using var f = await SyncedPair.Synced("D/sub/f");
        byte[]? rights = null;
        await f.Journal(async observed =>
        {
            try
            {
                await observed();
                Check.Require(f.Row("D")!.Local is { Size: -1 }, "The folder above was not observed as unread");
                ReplaceSubfolder(f);
                await observed(); await f.Turns(); await f.RequireSent([], "D/sub/f");
            }
            finally { TestDoubles.AclFixture.Restore(f.At("D"), rights!); }
            await observed(); await f.Turns();
        }, () => rights = TestDoubles.AclFixture.Deny(f.At("D"), TestDoubles.AclFixture.MetadataAccess));
        await f.RequireSent([], "D/sub/f");
    }

    // The same with both reports in one write, in either order.
    private static async Task ReplacedBelowUnreadReported()
    {
        foreach (var aboveFirst in new[] { true, false })
        {
            await using var f = await SyncedPair.Synced("D/sub/f");
            LocalSeen above = f.Seen("D"), unread = new("D", LocalFacts.Unread(true, listedId: above.Facts!.FileId));
            ReplaceSubfolder(f);
            var sub = f.Seen("D/sub");
            await f.Observe(aboveFirst ? [unread, sub] : [sub, unread]);
            await f.Turns(); await f.RequireSent([], "D/sub/f");
            await f.Observe(sub, f.Seen("D/sub/f"));
            await f.Observe(above);
            await f.Turns(); await f.RequireSent([], "D/sub/f");
        }
    }

    private static void ReplaceSubfolder(SyncedPair f)
    {
        Directory.Move(f.At("D/sub"), f.pc.At("aside")); Directory.CreateDirectory(f.At("D/sub"));
        System.IO.File.WriteAllBytes(f.At("D/sub/f"), [1]);
    }

    // A left-out folder that was never synced is moved and something that cannot be read, without a number, takes its old name.
    private static async Task ExclusionLeavesUnread()
    {
        await using var f = await SyncedPair.Synced();
        Directory.CreateDirectory(f.At("A")); System.IO.File.WriteAllBytes(f.At(File), [1]);
        await f.Exclude("A");
        await f.Observe(f.Seen("A"));
        Directory.Move(f.At("A"), f.At("B"));
        await f.Observe(new("A", LocalFacts.Unread(true)), f.Seen("B"));
        await f.Observe(f.Seen("B/f"));
        await f.Turns();
        await f.RequireSent([]);
    }

    // A left-out folder is stored as unread and then moved: its files stay left out.
    private static async Task ExclusionFollows()
    {
        await using var f = await SyncedPair.Synced(File);
        await f.Exclude("A");
        await f.Observe(new LocalSeen("A", LocalFacts.Unread(true)));
        Directory.Move(f.At("A"), f.At("B"));
        await f.Observe(new("A", null), f.Seen("B"), f.Seen("B/f"));
        await f.Turns();
        await f.RequireSent([], File);
    }

    // A listing stores the new folder before the journal ends the old name and repeats the arrival.
    private static async Task UnnumberedFolder()
    {
        await using var f = await SyncedPair.Synced(File);
        await f.Exclude("A");
        await f.Observe(new("A", null), new("A", LocalFacts.Unread(true)));
        Directory.Move(f.At("A"), f.At("B"));
        await f.Observe(f.Seen("B"));
        Check.Require(f.Row("A") is { Local: { IsFolder: true, Size: -1, FileId: 0 }, Base.LocalFileId: { } id } &&
            id != 0 && f.Row("B")?.Local?.FileId == id && OldNameOfLeftOutCheck.Rules(f) is ["A"], "The listing did not precede the departure");
        await f.Observe(new("A", null), f.Seen("B"));
        await f.Observe(f.Seen("B/f")); await f.Turns();
        await f.RequireSent([], File);
        Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["A", "B"] && System.IO.File.ReadAllBytes(f.At("B/f")) is [1] &&
            await f.InDropbox("B") == null, "The left-out folder went online after the listing");
    }

    // Another name that already had the number of a left-out unread file is not its new name when that file goes.
    private static async Task ExclusionNeedsArrival()
    {
        foreach (var numbered in new[] { false, true }) await ExclusionNeedsArrival(numbered);
    }

    private static async Task ExclusionNeedsArrival(bool numbered)
    {
        await using var f = await SyncedPair.Synced("left");
        await LinkedWhileUnread(f, numbered: numbered);
        System.IO.File.Delete(f.At("left"));
        await f.Observe(new LocalSeen("left", null));
        await f.Turns();
        await f.RequireSent(["Upload other"], "left");
    }

    // A left-out file that is unread before and after a write has not gone, whatever other name has its number.
    private static async Task ExclusionStays()
    {
        await using var f = await SyncedPair.Synced("left");
        f.cloud.User.Delete("/Parent/left");
        await LinkedWhileUnread(f, () => f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("left", null)], null, default));
        await f.Observe(f.Seen("left"));
        await f.Turns();
        await f.RequireSent(["Upload other"]);
        Check.Require(System.IO.File.Exists(f.At("left")), "The left-out file was taken off the PC");
    }

    private static async Task NewItemUnderOldName()
    {
        await using var f = await LeftOutUnsynced();
        System.IO.File.Move(f.At("left"), f.At("moved")); System.IO.File.WriteAllBytes(f.At("left"), [2]);
        await f.Observe(f.Seen("left"), f.Seen("moved"));
        await f.Turns();
        await f.RequireSent([]);
        Check.Require(OldNameOfLeftOutCheck.Rules(f) is ["left", "moved"] && System.IO.File.ReadAllBytes(f.At("left")) is [2] &&
            System.IO.File.ReadAllBytes(f.At("moved")) is [1] && await f.InDropbox("left") == null && await f.InDropbox("moved") == null,
            "The save did not keep both versions on the PC alone");
    }

    // The user ticks the item under its new name: a further rename does not leave it out again.
    private static async Task TickStays()
    {
        await using var f = await LeftOutUnsynced();
        await f.Observe(new LocalSeen("left", LocalFacts.Unread(false, listedId: f.Row("left")!.Local!.FileId)));
        System.IO.File.Move(f.At("left"), f.At("moved"));
        await f.Observe(new("left", null), f.Seen("moved"));
        await f.Turns(); await f.RequireSent([]);
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Single().Path == "moved", "The left-out file did not take its exclusion along before the tick");
        await f.Exclude();
        System.IO.File.Move(f.At("moved"), f.At("again"));
        await f.Observe(new("moved", null), f.Seen("again"));
        await f.Turns();
        await f.RequireSent(["Upload again"]);
    }

    // A file that Sync Shark never reads is deleted: the journal names only its number.
    private static async Task SkippedThenDeleted()
    {
        await using var f = await SyncedPair.Synced();
        await f.Journal(async observed =>
        {
            System.IO.File.WriteAllBytes(f.At("left"), [1]); System.IO.File.SetAttributes(f.At("left"), FileAttributes.Offline);
            await observed(); await f.Turns();
            Check.Require(f.Row("left") is { Local.Size: -1, LastError: not null }, "The online-only file of another app has no notice");
            System.IO.File.Delete(f.At("left"));
            await observed(); await f.Turns();
        });
        Check.Require(f.Row("left") == null, "A deleted file kept its notice: " + f.Row("left")?.LastError);
    }

    // The same for a file whose facts could not be read when the PC was listed.
    private static async Task UnreadableThenDeleted()
    {
        await using var f = await SyncedPair.Synced();
        System.IO.File.WriteAllBytes(f.At("left"), [1]);
        var rights = TestDoubles.AclFixture.Deny(f.At("left"), TestDoubles.AclFixture.MetadataAccess);
        await Listed(f); await f.Turns();
        Check.Require(f.Row("left") is { Local.Size: -1, LastError: nameof(TextKey.FailLocalUnreadable) }, "The unreadable file has no notice");
        await f.Journal(async observed =>
        {
            TestDoubles.AclFixture.Restore(f.At("left"), rights); System.IO.File.Delete(f.At("left"));
            await observed(); await f.Turns();
        });
        Check.Require(f.Row("left") == null, "A deleted unreadable file is still retried: " + f.Row("left")?.LastError);
    }

    // Nothing is moved to an unread file, but it can be where a file that is gone went, also beside another new name: the old names stay in
    // Dropbox as long as it is there unread.
    private static async Task UnreadIsNoNewName()
    {
        await using var f = await SyncedPair.Synced("old", "gone");
        LocalSeen Unread(string path, string of) => new(path, LocalFacts.Unread(false, TextKey.SkipLink, f.Row(of)!.Local!.FileId));
        System.IO.File.Move(f.At("old"), f.At("new"));
        // They stand on the disk as files that are skipped there too, where each try looks.
        foreach (var name in new[] { "other", "link" }) { System.IO.File.WriteAllBytes(f.At(name), [1]); System.IO.File.SetAttributes(f.At(name), FileAttributes.Offline); }
        await f.Observe(new("old", null), f.Seen("new"), Unread("other", "old"), new("gone", null), Unread("link", "gone"));
        await f.Turns();
        await f.RequireSent(["Upload new"], "old", "gone");
        await f.Observe(new("other", null), new("link", null));
        await f.Turns();
        await f.RequireSent(["DeleteRemote old", "DeleteRemote gone"], "new");
    }

    // A folder cannot be listed while the folder above it syncs again, and a file in it gets other content with its old size and time. Each file that the
    // scan missed is read once: the edited one waits for a choice, the other one is unchanged. A file that the scan saw is not read.
    private static async Task MissedReadOnce()
    {
        const string folder = "A/sub", same = folder + "/same", edited = folder + "/edited";
        await using var f = await SyncedPair.Synced(File, same, edited);
        var read = new List<string>();
        f.Files = new ReadsTold(f.Files, read.Add);
        var range = await MovedIntoRangeCheck.SyncAgain(f, "A", OneSidePolicy.RespectDeletes);
        var old = f.Seen(edited);
        var time = System.IO.File.GetLastWriteTimeUtc(f.At(edited));
        System.IO.File.WriteAllBytes(f.At(edited), [2]);
        System.IO.File.SetLastWriteTimeUtc(f.At(edited), time);
        Check.Require(f.Seen(edited) == old, "The edit shows in the facts of the file");
        await f.Denied(folder, (uint)System.Security.AccessControl.FileSystemRights.ListDirectory, () => MovedIntoRangeCheck.Listed(f, range));
        Check.Require(f.Row(File)!.Base is { Missed: false } && f.Row(same)!.Base is { Missed: true } && f.Row(edited)!.Base is { Missed: true }, "Not exactly the files of the unread folder were missed");
        await f.Observe(f.Seen(folder), f.Seen(same), old);
        await f.Turns();
        Check.Require(f.Row(edited) is { Base.Missed: true, LastError: nameof(TextKey.FailChooseVersion) }, "The edit does not wait for a choice: " + f.Row(edited)?.LastError);
        Check.Require(f.Row(same) is { Base.Missed: false, LastError: null }, "The unchanged file kept its mark or has a notice: " + f.Row(same)?.LastError);
        f.cloud.User.Edit("/Parent/" + same, [1]);
        f.cloud.User.Edit("/Parent/" + File, [1]);
        await f.ObserveDropbox();
        await f.Turns();
        TreeCompare.Multiset([same, edited], read, "Read: " + string.Join(", ", read));
        await f.RequireSent([], File, same, edited);
    }

    /// <summary>Tells each file whose content is read.</summary>
    private sealed class ReadsTold(ILocalFiles files, Action<string> reading) : TestDoubles.PortableNames(files)
    {
        public override LocalReadStream Source(PairDef pair, string path, LocalFacts? expected)
        {
            reading(path);
            return base.Source(pair, path, expected);
        }
    }

    private static async Task<SyncedPair> LeftOutUnsynced()
    {
        var f = await SyncedPair.Synced();
        System.IO.File.WriteAllBytes(f.At("left"), [1]);
        await f.Exclude("left");
        await f.Observe(f.Seen("left"));
        return f;
    }

    /// <summary>The synced file "left" is left out and stored as unread; then a second name with its number is seen.</summary>
    private static async Task LinkedWhileUnread(SyncedPair f, Func<Task>? before = null, bool numbered = false)
    {
        await f.Exclude("left");
        if (before != null) await before();
        await f.Observe(new LocalSeen("left", LocalFacts.Unread(false, listedId: numbered ? f.Row("left")!.Local!.FileId : 0)));
        f.pc.Apply("pair", new("", Side.Local, StimulusKind.HardLink, "left", "other"));
        await f.Observe(f.Seen("other"));
    }

    internal static async Task Listed(SyncedPair f)
    {
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var result = await Repair.RunAsync(f.pair, volume, f.db.Observed, f.cloud, false, null, log, stop.Token);
        Check.Require(result is { LocalComplete: true }, "The Repair did not list the PC");
    }
}
