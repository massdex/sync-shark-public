using System.Reflection;
using System.Security.AccessControl;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced folder is renamed and the pair decides after every single write of the reader: what the folder held is moved in Dropbox, never deleted.</summary>
internal static class RenamedFolderCheck
{
    // winioctl.h USN_REASON_RENAME_OLD_NAME, USN_REASON_RENAME_NEW_NAME
    private const uint OldName = 0x1000, NewName = 0x2000;
    private static readonly string[] Held = ["f", "g", "h"];

    public static Task Run() => Check.All([.. new Func<Task>[] { OldNameTaken, HalvesInTwoReads, OnlyRenamed, RefusedThenRead, FileDeletedBefore, MovedOut, LeftOut, LeftOutNeverSynced, OntoGoneFolder, CapitalsOnly }
        .Select(check => new Check(check.Method.Name, check))]);

    /// <summary>Runs an action after each write of observed changes, before the reader goes on.</summary>
    public class AfterWrite : DispatchProxy
    {
        internal IObservedStore Store = null!;
        internal Func<JournalPosition?, Task> Written = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var applied = method!.Invoke(Store, BindingFlags.DoNotWrapExceptions, null, args, null);
            return method.Name == nameof(Store.ApplyLocalAsync) && args![1] is IReadOnlyList<LocalSeen> { Count: > 0 } ? applied is Task<PathScope> rules ? Then(rules, args[2] as JournalPosition) : Then((Task)applied!, args[2] as JournalPosition) : applied;
        }
        private async Task Then(Task applied, JournalPosition? position) { await applied; await Written(position); }
        private async Task<PathScope> Then(Task<PathScope> applied, JournalPosition? position) { await Then((Task)applied, position); return await applied; }
    }

    // The first read that holds the folder's rename ends between its two halves.
    private sealed class SplitJournal(long folder) : IVolumeJournal
    {
        private readonly UsnJournal real = new();
        internal ulong? Half;
        public (ulong First, JournalPosition Tail) Retained(string root) => real.Retained(root);
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
        {
            var page = await real.ReadAsync(root, from, end, bytes, ct);
            if (Half != null || page.Records?.FirstOrDefault(r => unchecked((long)r.FileId) == folder && (r.Reason & (OldName | NewName)) == OldName) is not { } old) return page;
            Half = old.Usn;
            return page with { ConsumedNextUsn = page.Records.First(r => r.Usn > old.Usn).Usn, Records = [.. page.Records.Where(r => r.Usn <= old.Usn)] };
        }
    }

    // The change is there before the reader starts, so one read holds all of it. Every row is a write of its own, and the pair takes its turns after each.
    internal static async Task Observed(SyncedPair f, Action change, Func<Func<Task>, Task>? check = null, IVolumeJournal? journal = null, Action<JournalPosition?>? written = null)
    {
        var store = DispatchProxy.Create<IObservedStore, AfterWrite>();
        var writes = (AfterWrite)(object)store;
        writes.Store = f.db.Observed;
        writes.Written = async position => { written?.Invoke(position); await f.Turns(); };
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

    private static async Task OnlyRenamed()
    {
        await using var f = await SyncedPair.Synced(In("A"));
        var original = await Ids(f, In("A"));
        await Observed(f, () => Rename(f));
        await f.RequireSent(["MoveRemote B"]);
        await RequireMoved(f, "B", original);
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
