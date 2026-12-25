using SyncShark.Core.LocalFeed;
using static SyncShark.Core.Tests.Loop.MovedIntoNewFolderCheck;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A read of the change journal ends in the middle of what a program did, so the disk is already further than the page. The pair decides after every
/// single write of the reader: a left-out item stays left out under its new name, and a synced one keeps its history in Dropbox.</summary>
internal static class MovedAcrossPagesCheck
{
    // Known limit with names in the records, which only an administrator gets: the page names the item where it no longer is, and nothing tells where it went.
    private const string Unnamed = "ChangedThenMoved";

    // The items that are synced before the change, where A goes, whether B is unread at first, what the first page tells and what the page after it tells.
    private static readonly (string Name, string[] Known, string Target, bool Unread, Action<SyncedPair> Told, Action<SyncedPair>? Later)[] Moves =
    [
        ("ReadableAgainOnePage", ["B/old"], "B/A", true, f => { Touch(f, "B"); Move(f, "A", "B/A"); }, null),
        ("ReadableAgainThenMoved", ["B/old"], "B/A", true, f => Touch(f, "B"), f => Move(f, "A", "B/A")),
        ("MovedThenReadableAgain", ["B/old"], "B/A", true, f => Move(f, "A", "B/A"), f => Touch(f, "B")),
        ("MadeThenMoved", [], "N/A", false, f => Make(f, "N"), f => Move(f, "A", "N/A")),
        ("RenamedThenMoved", ["K/old"], "N/A", false, f => Move(f, "K", "N"), f => Move(f, "A", "N/A")),
        ("RenamedAndMovedOnePage", ["K/old"], "N/A", false, f => { Move(f, "K", "N"); Move(f, "A", "N/A"); }, null),
        ("MadeThenMovedOldNameTaken", [], "N/A", false, f => Make(f, "N"), f => { Move(f, "A", "N/A"); UnreadMoveCheck.TakeOldName(f, folder: true); }),
        ("ChangedThenOldNameTakenByFolder", ["D/old"], "D/A", false, f => Touch(f, "A"), f => { Move(f, "A", "D/A"); UnreadMoveCheck.TakeOldName(f, folder: true); }),
        ("ChangedThenOldNameTakenByFile", ["D/old"], "D/A", false, f => Touch(f, "A"), f => { Move(f, "A", "D/A"); UnreadMoveCheck.TakeOldName(f, folder: false); }),
        ("ChangedThenOldNameTakenByKnown", ["D/old", "K/old"], "D/A", false, f => Touch(f, "A"), f => { Move(f, "A", "D/A"); Move(f, "K", "A"); }),
        ("KnownTakesOldNameOnePage", ["K/old"], "N/A", false, f => { Make(f, "N"); Move(f, "A", "N/A"); Move(f, "K", "A"); }, null),
        (Unnamed, ["D/old"], "D/A", false, f => Touch(f, "A"), f => Move(f, "A", "D/A")),
    ];

    public static Task Run() => Check.All([
        .. from move in Moves from folder in new[] { true, false } from before in Enum.GetValues<Before>() from named in new[] { true, false }
           where !(named && move.Name == Unnamed)
           select new Check($"{move.Name} {(folder ? "folder" : "file")} {before}{(named ? " named" : "")}", () => Moved(move.Known, move.Target, move.Unread, move.Told, move.Later, folder, before, named))]);

    // The first read ends where the first part of the change ended; the disk has all of it.
    internal sealed class CutJournal : IVolumeJournal
    {
        private readonly UsnJournal real = new();
        internal ulong Cut;
        public (ulong First, JournalPosition Tail) Retained(string root) => real.Retained(root);
        public Task<NtfsUsnPage> ReadAsync(string root, JournalPosition start, JournalPosition? end, int bytes, CancellationToken ct) =>
            real.ReadAsync(root, start, start.NextUsn < Cut ? start with { NextUsn = Cut } : end, bytes, ct);
    }

    // A change of the attributes alone: a record that names the item and says nothing about its place.
    private static void Touch(SyncedPair f, string path) => File.SetAttributes(f.At(path), File.GetAttributes(f.At(path)) ^ FileAttributes.NotContentIndexed);

    // What was refused or waits has a later try of its own; here each comes at once, for as long as one sends something.
    internal static async Task Retried(SyncedPair f)
    {
        for (var count = -1; count != f.sent.Count;)
        {
            count = f.sent.Count;
            foreach (var row in await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).ToArrayAsync()) await f.db.Pairs.RetryAsync(f.pair.Id, row.Key, default);
            await f.Turns();
        }
    }

    private static async Task Moved(string[] known, string target, bool unread, Action<SyncedPair> told, Action<SyncedPair>? later, bool folder, Before before, bool named)
    {
        string[] files = folder ? ["/f", "/g"] : [""];
        await using var f = await SyncedPair.Synced(before == Before.LeftOutNeverSynced ? known : [.. known, .. files.Select(x => "A" + x)]);
        if (before == Before.LeftOutNeverSynced)
        {
            if (folder) Make(f, "A");
            foreach (var x in files) File.WriteAllBytes(f.At("A" + x), [1]);
        }
        if (before != Before.Synced) { await f.Exclude("A"); await f.Observe(f.Seen("A")); }
        if (unread) await f.Observe(new LocalSeen("B", LocalFacts.Unread(true, listedId: f.Row("B")!.Local!.FileId)));
        var original = await Task.WhenAll(files.Select(x => f.InDropbox("A" + x)));
        var other = await Task.WhenAll(known.Select(f.InDropbox));
        var journal = new CutJournal();
        await RenamedFolderCheck.Observed(f, () =>
        {
            told(f);
            if (later == null) return;
            journal.Cut = journal.Retained(Path.GetPathRoot(f.pair.LocalRoot)!).Tail.NextUsn;
            later(f);
        }, journal: named ? new NamedJournal(f.pair, journal) : journal);
        await Retried(f);
        var sent = "Sent " + string.Join(", ", f.sent) + "; waiting " + string.Join(", ", (await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).ToArrayAsync()).Select(d => d.Key + "=" + f.Row(d.Key)?.LastError));
        var taken = File.Exists(f.At("A")) || Directory.Exists(f.At("A"));
        // Dropbox still holds what is left out under the old name, so that name stays left out there.
        if (taken && before != Before.LeftOutSynced) Check.Require(await f.InDropbox("A") is { } now && now.IsFolder == Directory.Exists(f.At("A")), "What took the old name is not in Dropbox. " + sent);
        for (var i = 0; i < known.Length; i++)
            if (File.Exists(f.At(known[i]))) Check.Require((await f.InDropbox(known[i]))?.Id == other[i]!.Id, known[i] + " lost its history in Dropbox. " + sent);
        var rules = f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Select(e => PathNames.Key(e.Path)).ToArray();
        string[] Kept(IEnumerable<string> paths) => [.. paths.Where(p => !rules.Any(rule => PathNames.IsSelfOrUnderKey(PathNames.Key(p), rule))).Order(StringComparer.Ordinal)];
        var pc = Kept(Directory.EnumerateFileSystemEntries(f.pair.LocalRoot, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(f.pair.LocalRoot, p).Replace('\\', '/')));
        var dropbox = Kept(f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Select(e => PathNames.RelativeUnderDropboxRoot(f.pair.RemoteRoot, e.Path)).OfType<string>().Where(p => p.Length != 0));
        Check.Require(pc.SequenceEqual(dropbox), $"The PC holds {string.Join(", ", pc)} and Dropbox {string.Join(", ", dropbox)}. " + sent);
        // K is renamed to N or to A: what it held is moved in Dropbox too, unless that name is left out.
        for (var i = 0; i < known.Length; i++)
            foreach (var to in Kept(["N/old", "A/old"]).Where(to => known[i] == "K/old" && File.Exists(f.At(to))))
                Check.Require((await f.InDropbox(to))?.Id == other[i]!.Id, to + " lost its history in Dropbox. " + sent);
        if (before == Before.Synced)
        {
            for (var i = 0; i < files.Length; i++)
                Check.Require(await f.InDropbox(target + files[i]) is { } at && (at.Id == original[i]!.Id || taken && !folder), "A synced file lost its history in Dropbox. " + sent);
            return;
        }
        Check.Require(await f.InDropbox(target) == null && !f.sent.Any(s => s.Contains(" " + target, StringComparison.Ordinal)), "A left-out item went to Dropbox. " + sent);
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Any(e => e.Path == target), "The exclusion did not follow the item. " + sent);
        for (var i = 0; i < files.Length; i++)
            Check.Require((await f.InDropbox("A" + files[i]))?.Id == original[i]?.Id || original[i] == null, "Dropbox lost what is left out. " + sent);
    }
}
