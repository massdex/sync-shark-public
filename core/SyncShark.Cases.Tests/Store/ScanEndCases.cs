using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Cases.Tests.Store;

/// <summary>The end of the scan of a folder that syncs again, with a folder in it that could not be read, and with the same folder read.</summary>
internal static class ScanEndCases
{
    private const string Folder = "F", Inner = "F/in", Deleted = "F/in/deleted", Edited = "F/in/edited", Same = "F/in/same";

    internal static Task Run(Db db, string root) => Check.All([
        ..from unread in new Side?[] { null, Side.Local, Side.Remote } select new Check($"{nameof(NoRecordYet)}, unread {unread}", () => NoRecordYet(db, root, unread)),
        ..from unread in new Side?[] { null, Side.Local, Side.Remote } select new Check($"{nameof(OldRecord)}, unread {unread}", () => OldRecord(db, root, unread))]);

    // While the folder was not synced, one file was deleted on the device and one got an older version there. Known is what both sides had before.
    // Taking that for the last sync deletes the first in Dropbox and sends the older version over Dropbox's.
    private static Task NoRecordYet(Db db, string root, Side? unread) => On(db, root, async (id, synced) =>
    {
        await Observe(db, id, unread, synced);
        if (unread == null) await Changed(db, id, synced);
        await Scanned(db, id);
        Check.Require(Row(db, id, Same).Base != null == (unread == null), $"A file that is the same on both sides {(unread == null ? "does not count" : "counts")} as synced");
        if (unread != null) { await Observe(db, id, null, synced); await Changed(db, id, synced); }
        foreach (var path in new[] { Deleted, Edited })
        {
            var step = Decider.For(new(Row(db, id, path), null, synced.AddMinutes(1), null, false, null, null, ".hop"));
            Check.Require(step.Op == Op.Download, $"{path} is decided as {step.Op}");
        }
    });

    // A file was synced before and differs from that on the device. The scan takes the record away only where it found the difference.
    private static Task OldRecord(Db db, string root, Side? unread) => On(db, root, async (id, synced) =>
    {
        await Observe(db, id, null, synced);
        var row = Row(db, id, Edited);
        await db.Base.RecordAsync(id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
        await Changed(db, id, synced);
        await Folders(db, id, unread);
        var before = Row(db, id, Edited);
        Check.Require(before is { Base: not null, Local.Size: 2 }, "The file has no record, or its change is not known");
        await Scanned(db, id);
        Check.Require(Row(db, id, Edited).Base == (unread == null ? null : before.Base), $"The old record {(unread == null ? "stayed" : "went")}");
    });

    private static async Task On(Db db, string root, Func<string, DateTimeOffset, Task> check)
    {
        const string id = "scan-end";
        await db.Pairs.AddAsync(new(id, "Pair A", root, "", "dropbox", "account", new([], [], FirstSyncs: [Range]), null, null), default);
        try { await check(id, DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds())); }
        finally { await db.Pairs.RemoveAsync(id, default); }
    }

    private static readonly FirstSyncRange Range = new(Folder, FirstRunPolicy.DropboxWins, OneSidePolicy.KeepEverything);
    private static Task Scanned(Db db, string id) => db.Pairs.MarkScannedAsync(id, Range, default);
    private static ItemRow Row(Db db, string id, string path) => db.Pairs.Find(id, PathNames.Key(path))!;

    private static async Task Observe(Db db, string id, Side? unread, DateTimeOffset synced)
    {
        await Folders(db, id, null);
        string[] files = [Deleted, Edited, Same];
        await db.Observed.ApplyLocalAsync(id, [.. files.Select((path, i) => new LocalSeen(path, new(false, 10 + i, 1, synced.UtcTicks)))], null, default);
        await db.Observed.ApplyRemoteAsync(id, [.. files.Select(path => new RemoteSeen(path, new(false, path, "rev", "hash", 1, synced.ToUnixTimeSeconds())))], null, default);
        await Folders(db, id, unread);
    }

    private static async Task Folders(Db db, string id, Side? unread)
    {
        await db.Observed.ApplyLocalAsync(id, [new(Folder, new(true, 1, 0, 0)), new(Inner, unread == Side.Local ? LocalFacts.Unread(true, listedId: 2) : new(true, 2, 0, 0))], null, default);
        await db.Observed.ApplyRemoteAsync(id, [new(Folder, new(true, Folder, null, null, 0, 0)), new(Inner, new(true, Inner, null, null, unread == Side.Remote ? -1 : 0, 0))], null, default);
    }

    private static Task Changed(Db db, string id, DateTimeOffset synced) =>
        db.Observed.ApplyLocalAsync(id, [new(Deleted, null), new(Edited, new(false, 11, 2, synced.AddHours(-1).UtcTicks))], null, default);
}
