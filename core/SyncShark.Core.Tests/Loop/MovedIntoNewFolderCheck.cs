using System.Collections.Concurrent;
using SyncShark.Core.LocalFeed;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A known file or folder is moved into a folder that arrives in the same read of the change journal, and the pair decides after every single write
/// of the reader: a left-out item stays left out, and a synced one keeps its history in Dropbox.</summary>
internal static class MovedIntoNewFolderCheck
{
    internal enum Before { LeftOutNeverSynced, LeftOutSynced, Synced }

    // The items that are synced before the change, where A goes, and the change.
    private static readonly (string Name, string[] Known, string Target, Action<SyncedPair> Change)[] Moves =
    [
        ("NewFolder", [], "N/A", f => { Make(f, "N"); Move(f, "A", "N/A"); }),
        ("Nested", [], "N/M/A", f => { Make(f, "N/M"); Move(f, "A", "N/M/A"); }),
        ("RenamedInPage", [], "N/A", f => { Make(f, "First"); Move(f, "A", "First/A"); Move(f, "First", "N"); }),
        ("MadeAgain", ["N/old"], "N/A", f => { Directory.Delete(f.At("N"), true); Make(f, "N"); Move(f, "A", "N/A"); }),
        ("BelowRenamed", ["P/Q/old"], "N/Q/A", f => { Move(f, "P", "N"); Move(f, "A", "N/Q/A"); }),
        ("BelowArrived", [], "N/M/A", f => { Directory.CreateDirectory(f.pc.At("outside/M")); Directory.Move(f.pc.At("outside"), f.At("N")); Move(f, "A", "N/M/A"); }),
        ("BelowRenamedInNew", ["B/old"], "N/B/A", f => { Make(f, "N"); Move(f, "B", "N/B"); Move(f, "A", "N/B/A"); }),
        ("OldNameTakenByFolder", [], "N/A", f => { Make(f, "N"); Move(f, "A", "N/A"); UnreadMoveCheck.TakeOldName(f, folder: true); }),
        ("OldNameTakenByFile", [], "N/A", f => { Make(f, "N"); Move(f, "A", "N/A"); UnreadMoveCheck.TakeOldName(f, folder: false); }),
    ];

    public static Task Run() => Check.All([
        .. Moves.SelectMany(move => EachCase(move.Name, (folder, before, named) => Moved(move.Known, move.Target, move.Change, folder, before, named))),
        new(nameof(DeletedBefore), DeletedBefore), new(nameof(Batches), Batches), new(nameof(Work), Work)]);

    /// <summary>One move as a folder and as a file, for each state before it, with and without names in the journal.</summary>
    internal static IEnumerable<Check> EachCase(string name, Func<bool, Before, bool, Task> moved) =>
        from folder in new[] { true, false } from before in Enum.GetValues<Before>() from named in new[] { true, false }
        select new Check($"{name} {(folder ? "folder" : "file")} {before}{(named ? " named" : "")}", () => moved(folder, before, named));

    // Windows names the records only for an administrator. This names each one in the pair, so both forms are checked whoever runs the checks.
    internal sealed class NamedJournal(PairDef pair, IVolumeJournal real) : IVolumeJournal
    {
        public (ulong First, JournalPosition Tail) Retained(string root) => real.Retained(root);
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
        {
            var page = await real.ReadAsync(root, from, end, bytes, ct);
            return page with { Records = page.Records?.Select(r => r with { Name = r.Name ?? Leaf(r.FileId, ct) }).ToArray() };
        }
        private string? Leaf(ulong id, CancellationToken ct)
        {
            try { return IdentityPaths.NamesById(pair.LocalRoot, LocalWalk.Expected(pair.Roots!), id, false, ct).Where(p => p.StartsWith(pair.LocalRoot, StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName).FirstOrDefault(); }
            catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { return null; }
        }
    }

    internal static void Make(SyncedPair f, string folder) => Directory.CreateDirectory(f.At(folder));
    internal static void Move(SyncedPair f, string from, string to) => Directory.Move(f.At(from), f.At(to));

    /// <summary>The known items and A, a file or a folder of <c>Files</c>, before A is moved, and what Dropbox holds of A.</summary>
    internal static async Task<(SyncedPair Pair, string[] Files, RemoteFacts?[] Original)> HoldingA(string[] known, bool folder, Before before)
    {
        string[] files = folder ? ["/f", "/g"] : [""];
        var f = await SyncedPair.Synced(before == Before.LeftOutNeverSynced ? known : [.. known, .. files.Select(x => "A" + x)]);
        if (before == Before.LeftOutNeverSynced)
        {
            if (folder) Make(f, "A");
            foreach (var x in files) File.WriteAllBytes(f.At("A" + x), [1]);
        }
        if (before != Before.Synced) { await f.Exclude("A"); await f.Observe(f.Seen("A")); }
        return (f, files, await Task.WhenAll(files.Select(x => f.InDropbox("A" + x))));
    }

    private static async Task Moved(string[] known, string target, Action<SyncedPair> change, bool folder, Before before, bool named)
    {
        var (f, files, original) = await HoldingA(known, folder, before);
        await using var pair = f;
        await RenamedFolderCheck.Observed(f, () => change(f), journal: named ? new NamedJournal(f.pair, new UsnJournal()) : null);
        var sent = "Sent " + string.Join(", ", f.sent);
        if (before == Before.Synced)
        {
            var taken = File.Exists(f.At("A")) || Directory.Exists(f.At("A"));
            // A file whose old name was taken is a new file at its new name, as after a move between folders that were there before.
            for (var i = 0; i < files.Length; i++)
                Check.Require(await f.InDropbox(target + files[i]) is { } now && (now.Id == original[i]!.Id || taken && !folder), "A synced file lost its history in Dropbox. " + sent);
            Check.Require(taken || !f.sent.Any(s => s.StartsWith("DeleteRemote A", StringComparison.Ordinal) || s.StartsWith("Upload " + target, StringComparison.Ordinal)), "A synced item was deleted or uploaded again. " + sent);
            return;
        }
        await RequireLeftOut(f, target, files, original, sent);
    }

    /// <summary>A left-out A is still left out at its new name, and Dropbox holds what it held of it.</summary>
    internal static async Task RequireLeftOut(SyncedPair f, string target, string[] files, RemoteFacts?[] original, string sent)
    {
        Check.Require(await f.InDropbox(target) == null && !f.sent.Any(s => s.Contains(" " + target, StringComparison.Ordinal)), "A left-out item went to Dropbox. " + sent);
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Any(e => e.Path == target), "The exclusion did not follow the item. " + sent);
        for (var i = 0; i < files.Length; i++)
            Check.Require((await f.InDropbox("A" + files[i]))?.Id == original[i]?.Id || original[i] == null, "Dropbox lost what is left out. " + sent);
    }

    // A file is deleted in a synced folder just before that is moved into the new one: it does not come back.
    private static async Task DeletedBefore()
    {
        await using var f = await SyncedPair.Synced("A/f", "A/deleted");
        var original = (await f.InDropbox("A/f"))!.Id;
        await RenamedFolderCheck.Observed(f, () => { File.Delete(f.At("A/deleted")); Make(f, "N"); Move(f, "A", "N/A"); });
        Check.Require((await f.InDropbox("N/A/f"))?.Id == original && await f.InDropbox("N/A/deleted") == null && await f.InDropbox("A") == null && !File.Exists(f.At("N/A/deleted")),
            "A file deleted before the move came back, or one that was moved lost its history: " + string.Join(", ", f.sent));
    }

    // A new folder with many files is stored part by part. A synced folder moved into it stays unread until all of it was listed; what changed beside it is synced too.
    private static async Task Batches()
    {
        await using var f = await SyncedPair.Synced("A/f", "beside");
        int parts = 0, unread = 0;
        await RenamedFolderCheck.Observed(f, () =>
        {
            Make(f, "N"); foreach (var i in Enumerable.Range(0, 20)) File.WriteAllBytes(f.At("N/" + i), [1]);
            Move(f, "A", "N/A"); File.WriteAllBytes(f.At("beside"), [1, 2]);
        }, written: position =>
        {
            if (position != null) return;
            if (Enumerable.Range(0, 20).Count(i => f.Row("N/" + i)?.Local != null) is > 0 and < 20) parts++;
            if (f.Row("N/A")?.Local is { Size: < 0 }) unread++; else throw new InvalidDataException("The moved folder was not unread while the new folder was listed");
        });
        Check.Require(parts > 1 && unread > parts, $"The new folder was stored in {parts} parts; the moved folder was unread in {unread} writes");
        Check.Require(f.Row("N/A")!.Local is { Size: >= 0 } && f.sent.Contains("MoveRemote N/A") && f.sent.Contains("Upload beside"), "Not all of the page was synced: " + string.Join(", ", f.sent));
    }

    // The statements of one page and how often each entry was read, for a new folder, for a known folder moved into a new one and for no new folder.
    private static async Task Work()
    {
        const int Files = 500;
        var repeated = new List<string>();
        foreach (var (name, change) in new (string, Action<SyncedPair>)[]
        {
            ("a new folder", f => Directory.Move(f.pc.At("fresh"), f.At("N"))),
            ("a known folder moved into a new one", f => { Make(f, "N"); Move(f, "A", "N/A"); }),
            ("a changed file", f => File.WriteAllBytes(f.At("beside"), [1, 2])),
            ("a renamed file", f => Move(f, "beside", "renamed")),
            ("a file moved between known folders", f => Move(f, "beside", "K/beside")),
        })
        {
            var statements = 0;
            var read = new ConcurrentQueue<string>();
            await TraceOpened(_ => Interlocked.Increment(ref statements), async () =>
            {
                await using var f = await SyncedPair.Synced([.. Enumerable.Range(0, Files).Select(i => "A/" + i), "beside", "K/kept"]);
                Directory.CreateDirectory(f.pc.At("fresh"));
                foreach (var i in Enumerable.Range(0, Files)) File.WriteAllBytes(f.pc.At("fresh/" + i), [1]);
                // The reader names each entry whose mark differs from the rules, each time it reads it.
                foreach (var folder in new[] { f.At("A"), f.pc.At("fresh") })
                    foreach (var file in Directory.EnumerateFiles(folder)) File.SetAttributes(file, LocalFacts.Excluded);
                await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log());
                var start = volume.Head(); change(f);
                await volume.AttachAsync(f.pair, () => new(f.pair), start, () => { }, (cause, _) => throw new InvalidDataException(cause), default, reconcile: (path, _, _) => read.Enqueue(path));
                Interlocked.Exchange(ref statements, 0);
                using var ended = new CancellationTokenSource();
                var pump = volume.RunAsync(ended.Token);
                try { await volume.ReachedAsync(f.pair.Id, volume.Head()).WaitAsync(Check.HangLimit); }
                finally { ended.Cancel(); try { await pump.WaitAsync(Check.HangLimit); } catch (OperationCanceledException) when (ended.IsCancellationRequested) { } }
            });
            Console.WriteLine($"Page with {name}: {Volatile.Read(ref statements)} statements, {read.Count} reads of {read.Distinct().Count()} marked entries");
            if (read.Count != read.Distinct().Count()) repeated.Add(name);
        }
        Check.Require(repeated.Count == 0, "Entries were read twice: " + string.Join(", ", repeated));
    }
}
