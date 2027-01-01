using System.Reflection;
using System.Security.AccessControl;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced folder is renamed or replaced and the pair decides after every single write of the reader: what is still on the PC is never deleted in Dropbox.</summary>
internal static class RenamedFolderCheck
{
    // winioctl.h USN_REASON_RENAME_OLD_NAME, USN_REASON_RENAME_NEW_NAME
    private const uint OldName = 0x1000, NewName = 0x2000;
    private static readonly string[] Held = ["f", "g", "h"];

    public static Task Run() => Check.All([.. new Func<Task>[] { OldNameTaken, HalvesInTwoReads, OldNameAlone, OnlyRenamed, Replaced, MovedOutOfReplaced, RefusedThenRead, FileDeletedBefore, MovedOut, LeftOut, LeftOutNeverSynced, OntoGoneFolder, CapitalsOnly, IntoWaitingFolder }
        .Select(check => new Check(check.Method.Name, check))]);

    /// <summary>Runs an action after each write of observed changes, and another one before each listing of an unread folder, before the reader goes on.</summary>
    public class AfterWrite : DispatchProxy
    {
        internal IObservedStore Store = null!;
        internal Func<JournalPosition?, Task> Written = null!;
        internal Func<Task>? Listing;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(Store.OpenRepairAsync) && Listing != null) return Open((string)args![0]!, (bool)args[1]!, (string?)args[2], (CancellationToken)args[3]!);
            var applied = method.Invoke(Store, BindingFlags.DoNotWrapExceptions, null, args, null);
            return method.Name == nameof(Store.ApplyLocalAsync) && args![1] is IReadOnlyList<LocalSeen> { Count: > 0 } ? applied is Task<PathScope> rules ? Then(rules, args[2] as JournalPosition) : Then((Task)applied!, args[2] as JournalPosition) : applied;
        }
        private async Task<IRepairSession> Open(string pair, bool firstSync, string? range, CancellationToken ct) { await Listing!(); return await Store.OpenRepairAsync(pair, firstSync, range, ct); }
        private async Task Then(Task applied, JournalPosition? position) { await applied; await Written(position); }
        private async Task<PathScope> Then(Task<PathScope> applied, JournalPosition? position) { await Then((Task)applied, position); return await applied; }
    }

    // The first read that holds the folder's rename ends between its two halves. With oldNameAlone the read that starts with that half ends there too.
    private sealed class SplitJournal(long folder, bool oldNameAlone = false) : IVolumeJournal
    {
        private readonly UsnJournal real = new();
        internal ulong? Half;
        internal bool Alone;
        public (ulong First, JournalPosition Tail) Retained(string root) => real.Retained(root);
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
        {
            var page = await real.ReadAsync(root, from, end, bytes, ct);
            if (Half != null && (!oldNameAlone || from.NextUsn != Half) || page.Records?.FirstOrDefault(r => unchecked((long)r.FileId) == folder && (r.Reason & (OldName | NewName)) == OldName) is not { } old) return page;
            Half = old.Usn; Alone = from.NextUsn == Half;
            return page with { ConsumedNextUsn = page.Records.First(r => r.Usn > old.Usn).Usn, Records = [.. page.Records.Where(r => r.Usn <= old.Usn)] };
        }
    }

    // The change is there before the reader starts, so one read holds all of it. Every row is a write of its own, and the pair takes its turns after each.
    internal static async Task Observed(SyncedPair f, Action change, Func<Func<Task>, Task>? check = null, IVolumeJournal? journal = null, Action<JournalPosition?>? written = null, bool listings = false)
    {
        var store = DispatchProxy.Create<IObservedStore, AfterWrite>();
        var writes = (AfterWrite)(object)store;
        writes.Store = f.db.Observed;
        writes.Written = async position => { written?.Invoke(position); await f.Turns(); };
        if (listings) writes.Listing = f.Turns;
        var root = Path.GetPathRoot(f.pair.LocalRoot)!;
        await f.Journal(check ?? (observed => observed()), change, log => journal != null ? new VolumeFeed(root, store, log, journal)
            : new VolumeFeed(root, store, log, SettingsParser.Load() with { StoreBatchRows = 1 }));
        await f.Turns();
    }

    private static string[] In(string folder) => [.. Held.Select(name => folder + "/" + name)];

    private static async Task<string[]> Ids(SyncedPair f, IEnumerable<string> paths) => [.. (await Task.WhenAll(paths.Select(f.InDropbox))).Select(facts => facts?.Id ?? "none")];

    private static async Task RequireMoved(SyncedPair f, string to, string[] original)
    {
        Check.Require((await Ids(f, In(to))).SequenceEqual(original), $"A file did not keep its history in Dropbox under {to}: {string.Join(", ", f.sent)}");
        foreach (var path in In(to)) Check.Require(f.Row(path) is { Local: not null, Base: not null }, path + " is not settled on both sides");
        foreach (var path in In("A")) Check.Require(await f.InDropbox(path) == null, "Dropbox still has " + path);
    }

    private static void Rename(SyncedPair f, string to = "B") => Directory.Move(f.At("A"), f.At(to));

    // A file is moved on one side into a folder that waits to leave the other one. The move is to be tried again later, but the file changes at its old name on
    // the other side: both names are decided at once, and what only the kept side has at the new one stays there.
    private static Task IntoWaitingFolder()
    {
        return Check.All([.. new[] { Side.Local, Side.Remote }.Select(emptied => new Check(emptied.ToString(), () => One(emptied)))]);

        static async Task One(Side emptied)
        {
            await using var f = await SyncedPair.Synced("a", "F/same");
            if (emptied == Side.Local) f.cloud.User.Move("/Parent/a", "/Parent/F/a");
            else
            {
                File.Move(f.At("a"), f.At("F/a"));
                await f.Observe(f.Seen("a"), f.Seen("F/a"));
            }
            await f.ObserveDropbox();
            var (from, to) = (f.Row("a")!, f.Row("F/a")!);
            var later = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
            await f.db.Base.RecordAsync(f.pair.Id, [new(from, RecordKind.Failed, from.Local, from.Remote, null, nameof(TextKey.RecycleFailed), later, to)], default);
            await f.Publish(f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Removals = [new("F", emptied)] }, default));
            if (emptied == Side.Local)
            {
                File.WriteAllBytes(f.At("a"), [2, 3]);
                await f.Observe(f.Seen("a"));
            }
            else
            {
                f.cloud.User.Edit("/Parent/a", [2, 3]);
                await f.ObserveDropbox();
            }
            var batch = DueBatch.Read(f.db, f.pair.Id, f.db.NowMs, int.MaxValue, default).Batch;
            Check.Require(batch.Rows.Any(r => r.Path == "F/a"), $"{emptied}: the new name did not come with the old one");
            await f.Turns();
            await f.RequireSent([emptied == Side.Local ? "Upload a" : "Download a"]);
        }
    }

    private static async Task OldNameTaken()
    {
        foreach (var folder in new[] { true, false })
        {
            await using var f = await SyncedPair.Synced(In("A"));
            var original = await Ids(f, In("A"));
            await Observed(f, () => { Rename(f); UnreadMoveCheck.TakeOldName(f, folder); });
            await RequireMoved(f, "B", original);
            Check.Require((await f.InDropbox("A"))?.IsFolder == folder, "What took the old name was not synced");
        }
    }

    // The first read ends before the old name and saves that position, so a stop of the app between the reads loses neither half.
    private static async Task HalvesInTwoReads()
    {
        foreach (var folder in new[] { true, false })
        {
            await using var f = await SyncedPair.Synced(In("A"));
            var original = await Ids(f, In("A"));
            var journal = new SplitJournal(f.Row("A")!.Local!.FileId);
            var saved = new List<ulong>();
            await Observed(f, () => { File.WriteAllBytes(f.At("before"), [3]); Rename(f); UnreadMoveCheck.TakeOldName(f, folder); }, journal: journal,
                written: position => { if (position != null) saved.Add(position.NextUsn); });
            Check.Require(journal.Half is { } half && saved.Count > 1 && saved[0] <= half, $"The first read saved a position between the halves: {string.Join(", ", saved)}, old name at {journal.Half}");
            await RequireMoved(f, "B", original);
            Check.Require(await f.InDropbox("before") != null, "The change before the rename was not synced");
        }
    }

    // A read holds nothing but the old name, as when that record ends the reader's wait: the pair decides before the new name is read.
    private static async Task OldNameAlone()
    {
        await using var f = await SyncedPair.Synced(In("A"));
        var original = await Ids(f, In("A"));
        var journal = new SplitJournal(f.Row("A")!.Local!.FileId, oldNameAlone: true);
        await Observed(f, () => Rename(f), journal: journal);
        Check.Require(journal.Alone, "No read held the old name alone");
        await RequireMoved(f, "B", original);
    }

    private static async Task OnlyRenamed()
    {
        await using var f = await SyncedPair.Synced(In("A"));
        var original = await Ids(f, In("A"));
        await Observed(f, () => Rename(f));
        await f.RequireSent(["MoveRemote B"]);
        await RequireMoved(f, "B", original);
    }

    // The folder leaves the pair and another one gets its name. What both hold stays the same file in Dropbox, only what is gone is deleted there, and
    // the exclusion of an item that left with the old folder stays at its name.
    private static async Task Replaced()
    {
        string[] both = [.. In("A"), "A/sub/f"];
        await using var f = await SyncedPair.Synced([.. both, "A/sub/gone", "A/x"]);
        await f.Exclude("A/x"); await f.Observe(f.Seen("A/x"));
        var original = await Ids(f, [.. both, "A/x"]);
        await Observed(f, () =>
        {
            Directory.CreateDirectory(f.pc.At("other/sub"));
            foreach (var path in both) File.WriteAllBytes(f.pc.At("other" + path[1..]), [2, 3]);
            Directory.Move(f.At("A"), f.pc.At("aside")); Directory.Move(f.pc.At("other"), f.At("A"));
        });
        var sent = "Sent " + string.Join(", ", f.sent);
        Check.Require(f.sent.Where(s => s.StartsWith("Delete", StringComparison.Ordinal)).SequenceEqual(["DeleteRemote A/sub/gone"]), "Not only what is gone was deleted. " + sent);
        Check.Require((await Ids(f, [.. both, "A/x"])).SequenceEqual(original), "A file did not keep its history in Dropbox. " + sent);
        foreach (var path in both) Check.Require((await f.InDropbox(path))!.Size == 2 && f.Row(path) is { Local: not null, Base: not null }, path + " is not synced. " + sent);
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual(["A/x"]), "The exclusion did not stay at its name. " + sent);
    }

    // A folder goes out of A, then A is deleted and made again. The pair also decides between the listings of the two: the new A is listed first,
    // or the files of the other folder would have no old name to be moved from.
    private static async Task MovedOutOfReplaced()
    {
        await using var f = await SyncedPair.Synced("A/sub/f", "A/sub/g", "A/gone");
        var original = await Ids(f, ["A/sub/f", "A/sub/g"]);
        await Observed(f, () => { Directory.Move(f.At("A/sub"), f.At("E")); Directory.Delete(f.At("A"), true); Directory.CreateDirectory(f.At("A")); }, listings: true);
        Check.Require((await Ids(f, ["E/f", "E/g"])).SequenceEqual(original), "A moved file did not keep its history in Dropbox: " + string.Join(", ", f.sent));
        Check.Require(await f.InDropbox("A") != null && await f.InDropbox("A/gone") == null, "Dropbox does not hold what the PC holds: " + string.Join(", ", f.sent));
    }

    // The new place cannot be read until later, by its facts or by its listing. A file that was deleted beside it is deleted at once.
    private static async Task RefusedThenRead()
    {
        foreach (var refused in new[] { (uint)FileSystemRights.ListDirectory, TestDoubles.AclFixture.MetadataAccess })
        {
            await using var f = await SyncedPair.Synced([.. In("A"), "beside"]);
            var original = await Ids(f, In("A"));
            byte[]? rights = null;
            await Observed(f, () =>
            {
                File.Delete(f.At("beside")); Rename(f); UnreadMoveCheck.TakeOldName(f, folder: true);
                rights = TestDoubles.AclFixture.Deny(f.At("B"), refused);
            }, async observed =>
            {
                try { await observed(); await f.RequireSent(["DeleteRemote beside"], In("A")); }
                finally { TestDoubles.AclFixture.Restore(f.At("B"), rights!); }
                await observed();
            });
            await RequireMoved(f, "B", original);
        }
    }

    private static async Task FileDeletedBefore()
    {
        foreach (var taken in new[] { true, false })
        {
            await using var f = await SyncedPair.Synced([.. In("A"), "A/deleted"]);
            var original = await Ids(f, In("A"));
            await Observed(f, () => { File.Delete(f.At("A/deleted")); Rename(f); if (taken) UnreadMoveCheck.TakeOldName(f, folder: true); });
            await RequireMoved(f, "B", original);
            foreach (var path in new[] { "A/deleted", "B/deleted" })
                Check.Require(await f.InDropbox(path) == null && !File.Exists(f.At(path)), "A file deleted before the rename came back as " + path);
        }
    }

    private static async Task MovedOut()
    {
        await using var f = await SyncedPair.Synced([.. In("A"), "beside"]);
        await Observed(f, () => Directory.Move(f.At("A"), f.pc.At("aside")));
        Check.Require(f.sent.Count != 0 && f.sent.All(s => s.StartsWith("DeleteRemote ", StringComparison.Ordinal)) && f.sent.Distinct().Count() == f.sent.Count,
            "A folder moved out of the pair was not deleted once: " + string.Join(", ", f.sent));
        Check.Require(await f.InDropbox("A") == null && await f.InDropbox("beside") != null, "Dropbox does not hold what the PC holds");
    }

    private static async Task LeftOut()
    {
        await using var f = await SyncedPair.Synced(In("A"));
        await f.Exclude("A");
        await Observed(f, () => { Rename(f); UnreadMoveCheck.TakeOldName(f, folder: true); });
        await f.RequireSent([], In("A"));
    }

    private static async Task LeftOutNeverSynced()
    {
        await using var f = await SyncedPair.Synced();
        Directory.CreateDirectory(f.At("A")); File.WriteAllBytes(f.At("A/f"), [1]);
        await f.Exclude("A");
        await f.Observe(f.Seen("A"));
        await Observed(f, () => Rename(f));
        await f.RequireSent([]);
    }

    // The new name is the name of another synced folder that is gone.
    private static async Task OntoGoneFolder()
    {
        await using var f = await SyncedPair.Synced([.. In("A"), "X/gone"]);
        var original = await Ids(f, In("A"));
        await Observed(f, () => { Directory.Delete(f.At("X"), true); Rename(f, "X"); });
        await RequireMoved(f, "X", original);
        Check.Require(await f.InDropbox("X/gone") == null && await f.InDropbox("A") == null, "A folder that is gone is still in Dropbox");
    }

    private static async Task CapitalsOnly()
    {
        await using var f = await SyncedPair.Synced(In("A"));
        var original = await Ids(f, In("A"));
        var unread = false;
        await Observed(f, () => f.pc.Apply("pair", new("", Side.Local, StimulusKind.RenameCase, "A", "a")), written: _ => unread |= f.Row("A")?.Local is not { Size: >= 0 });
        Check.Require(!unread, "A folder that only changed its capitals was stored as unread or gone");
        Check.Require(f.sent.Count != 0 && f.sent.All(s => s.StartsWith("RenameCaseRemote ", StringComparison.Ordinal)) && (await Ids(f, In("a"))).SequenceEqual(original), "New capitals of a folder did not reach Dropbox as a rename: " + string.Join(", ", f.sent));
    }
}
