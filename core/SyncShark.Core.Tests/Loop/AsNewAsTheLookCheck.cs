using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using static SyncShark.Core.Tests.Loop.BusyPairEndCheck;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A deletion, a rename on the PC and a move of a folder wait until the PC was read up to an end that was asked for after the loop had read their rows, and those rows are still the same then.
/// They wait for nothing else, and nothing else waits for them. The checks say where the change journal ends and how far it is read.</summary>
internal static class AsNewAsTheLookCheck
{
    public static Task Run() => Check.All([new(nameof(StoredBeforeTheQuestion), StoredBeforeTheQuestion),
        ..from folder in new[] { true, false } from again in new[] { true, false } select new Check($"{nameof(BackAsAnother)}, a folder {folder}, renamed once more {again}", () => BackAsAnother(folder, again)),
        ..from folder in new[] { true, false } from behind in new bool?[] { true, false, null } select new Check($"{nameof(CapitalsThenAName)}, a folder {folder}, the second name is {(behind switch { true => "behind the end", false => "stored before the question for the end", _ => "given after the first one went" })}", () => CapitalsThenAName(folder, behind)),
        ..from between in new[] { true, false } select new Check($"{nameof(SavedAsANewFile)}, read between the steps {between}", () => SavedAsANewFile(between)),
        new(nameof(RenamedInDropbox), RenamedInDropbox), new(nameof(TurnsFullOfRenames), TurnsFullOfRenames),
        new(nameof(EachByItsOwnEnd), EachByItsOwnEnd), new(nameof(OldNameNotInTheBatch), OldNameNotInTheBatch), new(nameof(ScansGoOn), ScansGoOn),
        new(nameof(SavedInEveryTurn), SavedInEveryTurn),
        ..from renamed in new[] { false, true } from behind in new[] { false, true } select new Check($"{nameof(WithASlowDownload)}, a rename {renamed}, the end is not reached {behind}", () => WithASlowDownload(renamed, behind)),
        ..from work in new[] { (Op: Op.DeleteRemote, Files: 12), (Op: Op.Download, Files: 12), (Op: Op.MoveRemote, Files: 1) } select new Check($"{nameof(Counted)}, {work.Op}", () => Counted(work.Op, work.Files, 5))]);

    /// <summary>The PC's side as the check tells it: where its journal ends, and how far it is read. Asked runs before each question for the end, Waited when the loop waits for one.</summary>
    private sealed class Journal(VolumeFeed volume)
    {
        internal ulong Last = 1, Read = 1;
        internal int Questions;
        internal Action Asked = () => { };
        internal Func<ulong, Task> Waited = _ => Task.CompletedTask;
        internal Action<string>? Walked;
        internal ILocalObserver Observer => Scripted(volume, () => { Questions++; Asked(); return Last; }, end => end <= Read, end => { Waited(end).GetAwaiter().GetResult(); Read = Math.Max(Read, end); }, root => Walked?.Invoke(root));
    }

    private static Task Running(SyncedPair f, Journal journal, IRemoteReader reader, IRemoteWriter writer, Func<PairLoop, IEnumerable<string>, Func<string, Func<bool>, Task>, Task> check, Action<string>? line = null) =>
        OneTurnEndCheck.Running(f, journal.Observer, Start, reader, writer, check, line);

    private static VolumeFeed Volume(SyncedPair f) => new(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log());
    private static bool Holds(SyncedPair f, string path) => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => PathNames.Same(e.Path, "/Parent/" + path));
    private static IRemoteWriter InBatchesOf(int size, IRemoteWriter account) =>
        Told.Of(account, (name, _, real) => name == "get_" + nameof(IRemoteWriter.UploadBatchMaximum) ? size : real());

    // P/A went to B, where it cannot be opened, and a new folder has its name. The loop has read that the file of P/A is gone; the unread place is stored before it asks for the end.
    private static async Task StoredBeforeTheQuestion()
    {
        await using var f = await SyncedPair.Synced("P/A/f", "B/x");
        var (file, folder) = ((await f.InDropbox("P/A/f"))!.Id, f.Row("P/A")!.Local!.FileId);
        Directory.Move(f.At("P/A"), f.At("B/A")); Directory.CreateDirectory(f.At("P/A"));
        await f.Observe(new("P/A/f", null), f.Seen("P/A"));
        await using var volume = Volume(f); var journal = new Journal(volume);
        journal.Asked = () => { if (journal.Questions == 1) f.Observe(new LocalSeen("B/A", LocalFacts.Unread(true, listedId: folder))).GetAwaiter().GetResult(); };
        await Running(f, journal, f.cloud, f.cloud, async (loop, sent, until) =>
        {
            foreach (var later in new[] { "later1", "later2" }) { f.cloud.User.Create("/Parent/" + later, [4]); await until(later + " is synced", () => f.Row(later)?.Base != null); } // The second one shows that the turn of the first is over.
            Check.Require((await f.InDropbox("P/A/f"))?.Id == file, "The file was deleted in Dropbox while its new place cannot be opened: " + string.Join(", ", sent));
            await f.Observe(f.Seen("B/A"), f.Seen("B/A/f")); loop.Signal();
            await until("the file is moved in Dropbox", () => Holds(f, "B/A/f") && !Holds(f, "P/A/f"));
            Check.Require((await f.InDropbox("B/A/f"))?.Id == file, "The file lost its history in Dropbox: " + string.Join(", ", sent));
        });
    }

    // X was moved out of the pair. The page up to the end that is waited for finds it back as Y; only the page behind it tells that Y is Z by now, or that Y stays.
    private static async Task BackAsAnother(bool folder, bool again)
    {
        string[] Items(string name) => folder ? [name, name + "/f"] : [name];
        await using var f = await SyncedPair.Synced(Items("X")[^1]);
        var id = (await f.InDropbox(Items("X")[^1]))!.Id;
        var end = again ? "Z" : "Y";
        Directory.Move(f.At("X"), f.pc.At("aside"));
        await f.Observe(new LocalSeen("X", null));
        await using var volume = Volume(f);
        var journal = new Journal(volume) { Last = 2 };
        journal.Waited = async reached =>
        {
            if (reached == 2)
            {
                Directory.Move(f.pc.At("aside"), f.At("Y"));
                await f.Observe([.. Items("Y").Select(f.Seen)]);
                if (again) Directory.Move(f.At("Y"), f.At("Z"));
                journal.Last = 3;
            }
            else if (again && f.Row("Z") == null) await f.Observe([new("Y", null), .. Items("Z").Select(f.Seen)]);
        };
        await Running(f, journal, f.cloud, f.cloud, async (loop, sent, until) =>
        {
            await until("all is synced", () => sent.Any() && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(sent.SequenceEqual(["MoveRemote " + end]) && (await f.InDropbox(Items(end)[^1]))?.Id == id && !Holds(f, "X") && (!again || !Holds(f, "Y")), $"Not exactly one move, from X to {end}: {string.Join(", ", sent)}");
        });
    }

    // "Doc" gets new capitals, "DOC", and then the name "Final". The capitals alone go to Dropbox only once the end is reached, and never when the second name is there by then.
    private static async Task CapitalsThenAName(bool folder, bool? behind)
    {
        string[] Items(string name) => folder ? [name, name + "/f"] : [name];
        await using var f = await SyncedPair.Synced(Items("Doc")[^1]);
        var id = (await f.InDropbox(Items("Doc")[^1]))!.Id;
        void Rename(string from, string to)
        {
            if (folder) Directory.Move(f.At(from), f.At(to));
            else File.Move(f.At(from), f.At(to));
        }
        async Task SecondName()
        {
            if (f.Row("Final") != null) return;
            Rename("DOC", "Final");
            await f.Observe([new("DOC", null), .. Items("Final").Select(f.Seen)]);
        }
        bool Capitals() => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => e.Path.EndsWith("/DOC", StringComparison.Ordinal));
        Rename("Doc", "DOC");
        await f.Observe([.. Items("DOC").Select(f.Seen)]);
        await using var volume = Volume(f);
        var journal = new Journal(volume) { Last = behind == false ? 1UL : 2 };
        var (waited, early) = (false, false);
        journal.Asked = () =>
        {
            if (behind == false && journal.Questions == 1) SecondName().GetAwaiter().GetResult();
        };
        journal.Waited = async _ =>
        {
            (waited, early) = (true, early || !waited && Capitals());
            if (behind == true) await SecondName();
        };
        await Running(f, journal, f.cloud, f.cloud, async (loop, sent, until) =>
        {
            await until("something goes to Dropbox", () => sent.Any());
            if (behind == null) await until("the capitals are synced", () => RepairChecks.Quiet(loop, f.db, f.pair, default));
            await SecondName();
            loop.Signal(); // The second name is told also when the loop did not wait for it.
            await until("all is synced", () => Holds(f, "Final") && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(sent.SequenceEqual(behind == null ? ["RenameCaseRemote DOC", "MoveRemote Final"] : ["MoveRemote Final"]) && waited == (behind != false) && !early,
                $"Not one move for each name that was the last one at an end, or one went before the end (waited {waited}, early {early}): {string.Join(", ", sent)}");
            Check.Require((await f.InDropbox(Items("Final")[^1]))?.Id == id && !Holds(f, "Doc"), "The item lost its history in Dropbox: " + string.Join(", ", sent));
        });
    }

    // A program saves "doc": the file goes aside, a new one gets its name, and the one aside is deleted. The loop reads the first step alone, or all of them at once: the new content
    // goes into the same file in Dropbox either way, so its history and its links stay.
    private static async Task SavedAsANewFile(bool between)
    {
        await using var f = await SyncedPair.Synced("doc");
        var id = (await f.InDropbox("doc"))!.Id;
        File.Move(f.At("doc"), f.At("aside"));
        if (between) await f.Observe(new("doc", null), f.Seen("aside"));
        File.WriteAllBytes(f.At("doc"), [2, 3]);
        File.Delete(f.At("aside"));
        Task Told() => f.Observe(f.Seen("doc"), new("aside", null));
        if (!between) await Told();
        await using var volume = Volume(f);
        var journal = new Journal(volume) { Last = between ? 2UL : 1 };
        journal.Waited = _ => Told();
        await Running(f, journal, f.cloud, f.cloud, async (loop, sent, until) =>
        {
            await until("something goes to Dropbox", () => sent.Any());
            await Told();
            loop.Signal(); // The rest is told also when the loop did not wait for it.
            await until("all is synced", () => RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(sent.SequenceEqual(["Upload doc"]) && await f.InDropbox("doc") is { Size: 2 } now && now.Id == id && !Holds(f, "aside"), $"The save did not go into the same file ({(await f.InDropbox("doc"))?.Id == id}): {string.Join(", ", sent)}");
        });
    }

    // Dropbox says where a file it renamed is now: the PC follows at once, wherever its own change journal ends.
    private static async Task RenamedInDropbox()
    {
        await using var f = await SyncedPair.Synced("x");
        f.cloud.User.Move("/Parent/x", "/Parent/y");
        await f.ObserveDropbox();
        await using var volume = Volume(f);
        var waits = 0;
        await Running(f, new(volume)
        {
            Last = 2,
            Waited = _ =>
            {
                Interlocked.Increment(ref waits);
                return Task.CompletedTask;
            }
        }, f.cloud, f.cloud, async (loop, sent, until) =>
        {
            await until("all is synced", () => sent.Any() && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(sent.SequenceEqual(["MoveLocal y"]) && Volatile.Read(ref waits) == 0 && File.Exists(f.At("y")) && !File.Exists(f.At("x")), $"Not one move on the PC without a wait, but {Volatile.Read(ref waits)} waits: {string.Join(", ", sent)}");
        });
    }

    // Renamed files fill the first two turns on a drive that is never quiet, and a new file is due behind them. Each of these turns waits for the reader once, and the file goes right after them.
    private static async Task TurnsFullOfRenames()
    {
        const int files = 4, batch = 2;
        await using var f = await SyncedPair.Synced([.. Enumerable.Range(0, files).Select(i => "old" + i)]);
        foreach (var i in Enumerable.Range(0, files)) File.Move(f.At("old" + i), f.At("new" + i));
        await f.Observe([.. Enumerable.Range(0, files).SelectMany(i => new[] { new("old" + i, null), f.Seen("new" + i) })]);
        var first = f.db.NowMs;
        while (f.db.NowMs == first) await Task.Yield(); // The renames are due before the file.
        File.WriteAllBytes(f.At("one"), [2]);
        await f.Observe(f.Seen("one"));
        await using var volume = Volume(f);
        var journal = new Journal(volume);
        var waits = 0;
        journal.Asked = () => journal.Last++;
        journal.Waited = _ =>
        {
            Interlocked.Increment(ref waits);
            return Task.CompletedTask;
        };
        await Running(f, journal, f.cloud, InBatchesOf(batch, f.cloud), async (loop, sent, until) =>
        {
            await until("all is synced", () => f.Row("one")?.Base != null && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(sent.SequenceEqual([.. Enumerable.Range(0, files).Select(i => "MoveRemote new" + i), "Upload one"]) && Volatile.Read(ref waits) == files / batch,
                $"Not one wait for each turn full of renames, but {Volatile.Read(ref waits)}: {string.Join(", ", sent)}");
        });
    }

    // The drive is never quiet, and with each question for its end one more file is gone. No later one puts an earlier one off. The first
    // end asked for after a file was read can give way to an older one that is reached; the second is the file's own; with the third question the turn begins in which it goes.
    private static async Task EachByItsOwnEnd()
    {
        string[] files = [.. Enumerable.Range(0, 10).Select(i => "gone" + i)];
        await using var f = await SyncedPair.Synced(files);
        await using var volume = Volume(f); var journal = new Journal(volume); var stored = new Dictionary<string, int>(); var late = new List<string>();
        journal.Asked = () =>
        {
            journal.Last++;
            foreach (var (file, at) in stored) if (journal.Questions > at + 3 && Holds(f, file) && !late.Contains(file)) late.Add(file);
            if (stored.Count == files.Length) return;
            var next = files[stored.Count]; File.Delete(f.At(next)); f.Observe(new LocalSeen(next, null)).GetAwaiter().GetResult(); stored.Add(next, journal.Questions);
        };
        File.WriteAllBytes(f.At("one"), [2]); await f.Observe(f.Seen("one"));
        await Running(f, journal, f.cloud, f.cloud, async (loop, sent, until) =>
        {
            await until("every file is deleted in Dropbox", () => !files.Any(file => Holds(f, file)));
            Check.Require(late.Count == 0, $"Put off by later deletions: {string.Join(", ", late)}");
        });
    }

    // One row is decided at a time. The new name of a folder comes first, and its old name is not among the rows of that turn.
    private static async Task OldNameNotInTheBatch()
    {
        await using var f = await SyncedPair.Synced("X/f");
        var id = (await f.InDropbox("X/f"))!.Id;
        Directory.Move(f.At("X"), f.At("A")); await f.Observe(new("X", null), f.Seen("A"), f.Seen("A/f"));
        Check.Require(DueBatch.Read(f.db, f.pair.Id, f.db.NowMs, 1, default).Batch is { Rows: [{ Path: "A" }], Moves: [{ From.Path: "X" }] }, "Setup: the old name is a row of the turn");
        await using var volume = Volume(f);
        await Running(f, new(volume), f.cloud, InBatchesOf(1, f.cloud), async (loop, sent, until) =>
        {
            await until("the folder is moved in Dropbox", () => Holds(f, "A/f") && !Holds(f, "X"));
            Check.Require((await f.InDropbox("A/f"))?.Id == id, "The folder was not moved as one: " + string.Join(", ", sent));
        });
    }

    // Dropbox replaces files and moves a folder in turn after turn on a drive that is never quiet, while one folder is ticked again and Sync again is pressed on an unread one. Both
    // are scanned before the last file has come, and nothing is deleted.
    private static async Task ScansGoOn()
    {
        string[] files = [.. Enumerable.Range(0, 10).Select(i => "file" + i)];
        await using var f = await SyncedPair.Synced(["F/a", "G/b", "M/c", .. files]);
        await MovedIntoRangeCheck.SyncAgain(f, "F", OneSidePolicy.KeepEverything);
        await f.Observe(new LocalSeen("G", LocalFacts.Unread(true, listedId: f.Row("G")!.Local!.FileId)));
        foreach (var file in files) { f.cloud.User.Edit("/Parent/" + file, [4, 5]); if (file == files[1]) f.cloud.User.Move("/Parent/M", "/Parent/N"); await f.ObserveDropbox(); }
        await using var volume = Volume(f); var journal = new Journal(volume); var scanned = new Dictionary<string, bool>();
        journal.Asked = () => journal.Last++;
        journal.Walked = root => scanned.TryAdd(root, new FileInfo(f.At(files[^1])).Length == 1);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Running(f, journal, Downloads(f, "file0", entered, release.Task), InBatchesOf(1, f.cloud), async (loop, sent, until) =>
        {
            await until("the first file comes", () => entered.Task.IsCompleted);
            loop.Retry([f.Row("G")!]); release.SetResult();
            await until("all is synced", () => f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0 && RepairChecks.Quiet(loop, f.db, f.pair, default));
            Check.Require(scanned.GetValueOrDefault("F") && scanned.GetValueOrDefault("G"), $"The folders were not scanned while the files came: {string.Join(", ", scanned)}; {string.Join(", ", sent)}");
            Check.Require(!sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)) && files.All(file => new FileInfo(f.At(file)).Length == 2) && new[] { "F/a", "G/b", "N/c" }.All(path => File.Exists(f.At(path)) && Holds(f, path)),
                "Something is not on both sides: " + string.Join(", ", sent));
        });
    }

    private static IRemoteReader Downloads(SyncedPair f, string slow, TaskCompletionSource entered, Task release) => Told.Of<IRemoteReader>(f.cloud, (name, args, real) =>
    {
        if (name != nameof(IRemoteReader.DownloadAsync) || !((string)args[0]!).EndsWith("/" + slow, StringComparison.Ordinal)) return real();
        entered.TrySetResult(); return Told.After<Stream>(release, real, (CancellationToken)args[2]!);
    });

    // A file is gone or renamed on the PC, and its turn has a slow download. On a quiet drive it does not wait for that. Where the end was not reached when the turn began, it goes in the turn
    // behind the download, and everything else goes on meanwhile.
    private static async Task WithASlowDownload(bool renamed, bool behind)
    {
        await using var f = await SyncedPair.Synced("gone");
        var id = (await f.InDropbox("gone"))!.Id;
        if (renamed) File.Move(f.At("gone"), f.At("new"));
        else File.Delete(f.At("gone"));
        File.WriteAllBytes(f.At("one"), [2]);
        f.cloud.User.Create("/Parent/slow", [3]);
        await f.ObserveDropbox();
        await f.Observe([new("gone", null), f.Seen("one"), .. renamed ? [f.Seen("new")] : Array.Empty<LocalSeen>()]);
        await using var volume = Volume(f);
        var journal = new Journal(volume) { Last = behind ? 2UL : 1 };
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        string change = renamed ? "MoveRemote new" : "DeleteRemote gone";
        string download = "Download slow";
        await Running(f, journal, Downloads(f, "slow", entered, release.Task), f.cloud, async (_, sent, until) =>
        {
            await until("the download runs", () => entered.Task.IsCompleted);
            await until("the upload is done while the download runs", () => f.Row("one")?.Base != null);
            if (!behind) await until("the change goes while the download runs", () => !Holds(f, "gone") && sent.Contains(change));
            Check.Require(Holds(f, "gone") == behind, "The change went before the PC was read up to its end: " + string.Join(", ", sent));
            release.SetResult();
            await until("all is done", () => !Holds(f, "gone") && f.Row("slow")?.Base != null && sent.Count() >= 3);
            Check.Require(sent.SequenceEqual(behind ? ["Upload one", download, change] : ["Upload one", change, download]) && (!renamed || (await f.InDropbox("new"))?.Id == id), "Not each change once and in its order: " + string.Join(", ", sent));
        });
    }

    // Rules are saved after every turn, while the loop goes on to the next one. The drive is quiet: each turn has its deletion.
    private static async Task SavedInEveryTurn()
    {
        string[] files = ["gone0", "gone1", "gone2"];
        await using var f = await SyncedPair.Synced(files);
        foreach (var file in files) { File.Delete(f.At(file)); await f.Observe(new LocalSeen(file, null)); }
        await using var volume = Volume(f); PairLoop? running = null; var (planned, saves) = (true, 0);
        void Save()
        {
            if (!planned || running == null) return;
            planned = false; saves++;
            SaveRules(f, r => r with { Exclusions = [new("nothing" + saves)] }, rules => running.RulesSaved(rules)).GetAwaiter().GetResult();
        }
        var observer = Scripted(volume, () => { Save(); return 1; }, _ => { Save(); return true; }, _ => { });
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Told.Of<IRemoteReader>(f.cloud, (name, _, real) => { if (name == "get_" + nameof(IRemoteReader.Clock)) planned = true; return real(); });
        var held = Told.Of(observer, (name, args, real) => name == nameof(ILocalObserver.AttachAsync) ? Told.After<Func<bool>>(ready.Task, real, (CancellationToken)args[^3]!) : real());
        await OneTurnEndCheck.Running(f, held, Start, reader, InBatchesOf(1, f.cloud), async (loop, sent, until) =>
        {
            running = loop; ready.SetResult();
            await until("the files are deleted in Dropbox, or the rules were saved many times", () => !files.Any(file => Holds(f, file)) || Volatile.Read(ref saves) > 2 * files.Length);
            Check.Require(!files.Any(file => Holds(f, file)) && saves >= files.Length, $"{saves} Saves put the deletions off: {string.Join(", ", sent)}");
        });
    }

    // Many files are gone, or are new in Dropbox, or one is renamed, on a quiet drive: each batch is one turn, and a renamed file has a second one, which finds nothing to do for its new name. The rows of a batch are read once more behind its end, the loop asks for one end in each,
    // and it looks for moves while it matches the rows: one look for each file in each of the two readings, and for a renamed one a look for each of its names.
    private static async Task Counted(Op op, int files, int batch)
    {
        var (gone, renamed) = (op == Op.DeleteRemote, op == Op.MoveRemote);
        string[] names = [.. Enumerable.Range(0, files).Select(i => "file" + i)];
        var readings = 0;
        var looks = new int[4];
        (int Turns, int Readings, int Questions, int MoveLocal, int MoveRemote, int DueLocalArrival, int DueRemoteArrival) counted = default;
        await Harness.SqlTrace.TraceOpened(sql =>
        {
            if (sql.Contains("held(key)", StringComparison.Ordinal) && sql.Contains("LIMIT", StringComparison.Ordinal)) Interlocked.Increment(ref readings);
            var look = LookKind(sql);
            if (look >= 0) Interlocked.Increment(ref looks[look]);
        }, async () =>
        {
            await using var f = await SyncedPair.Synced(gone || renamed ? names : []);
            foreach (var name in names)
            {
                if (gone) File.Delete(f.At(name));
                else if (renamed) File.Move(f.At(name), f.At("new" + name));
                else f.cloud.User.Create("/Parent/" + name, [1]);
            }
            if (gone || renamed) await f.Observe([.. names.Select(name => new LocalSeen(name, null)), .. renamed ? names.Select(name => f.Seen("new" + name)) : []]);
            else await f.ObserveDropbox();
            await using var volume = Volume(f);
            var journal = new Journal(volume);
            var quiet = Told.Of<IRemoteReader>(f.cloud, (name, args, real) => name == nameof(IRemoteReader.WaitForChangeAsync) ? Never((CancellationToken)args[1]!) : real());
            Interlocked.Exchange(ref readings, 0);
            Array.Clear(looks);
            await Running(f, journal, quiet, InBatchesOf(batch, f.cloud), async (loop, sent, until) =>
            {
                await until("all is synced", () => loop.Status.Phase == PairPhase.Idle && sent.Count() == files);
                var expected = (files + batch - 1) / batch;
                Console.WriteLine($"{files} {op}, at most {batch} in a turn: {counted.Turns} turns, {counted.Readings} readings of the rows, {counted.Questions} questions for the end, looks for moves {counted.MoveLocal}/{counted.MoveRemote}/{counted.DueLocalArrival}/{counted.DueRemoteArrival} (local source, remote source, local arrival, remote arrival)");
                Check.Require(counted == (renamed ? (2, 3, 2, 2, 0, 2, 0) : (expected, 2 * expected, expected, 0, gone ? 0 : 2 * files, gone ? 2 * files : 0, 0)),
                    $"Not the turns, readings of the rows, questions for the end and looks for moves that {files} {op} need: {counted}");
            }, line => { if (line.Contains("RecordAsync", StringComparison.Ordinal)) counted = (counted.Turns + 1, Volatile.Read(ref readings), journal.Questions, Volatile.Read(ref looks[0]), Volatile.Read(ref looks[1]), Volatile.Read(ref looks[2]), Volatile.Read(ref looks[3])); }); // Behind the last turn the loop only looks whether it can rest.
        });
        static async Task<bool> Never(CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return false; }
    }

    // The four statements by which matching looks for a move: the source rows and the new arrivals of a departed or an arriving id, on each side.
    private static int LookKind(string sql) =>
        sql.Contains("base_exists=1 AND local_exists=0 AND base_local_file_id=", StringComparison.Ordinal) ? 0 :
        sql.Contains("base_exists=1 AND remote_exists=0 AND base_remote_id=", StringComparison.Ordinal) ? 1 :
        sql.Contains("base_exists=0 AND local_exists=1 AND local_file_id=", StringComparison.Ordinal) ? 2 :
        sql.Contains("base_exists=0 AND remote_exists=1 AND dirty=1 AND remote_id=", StringComparison.Ordinal) ? 3 : -1;
}
