using System.Buffers.Binary;
using System.Reflection;
using SyncShark.Android.Storage;
using SyncShark.Core.Store;
using static SyncShark.Android.Tests.ObserverMoveTests;

namespace SyncShark.Android.Tests;

/// <summary>Moves items while a round of changes is read, looked at, listed or stored: only the whole move or a deletion ends an old name.</summary>
internal static class ObserverSignalTests
{
    private const string Id = "pair";

    private static ItemRow? Row(TestHost world, string path) => world.Store.Pairs.Find(Id, PathNames.Key(path));
    private static LocalFacts? Local(TestHost world, string path) => Row(world, path)?.Local;
    private static long Number(TestHost world, string path) => world.Seen(path).Facts!.FileId;
    private static string Outside(TestHost world) => Path.Combine(world.Disk.Root, "outside");

    // Files that Dropbox has too, in a store that no host works in: each check records by itself.
    private static async Task Synced(TestHost world, params string[] files)
    {
        await world.Open(); await world.Add(Id);
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(world.At(file))!);
            File.WriteAllText(world.At(file), file);
        }
        await world.Start(); await world.Settle();
        Check.Require(files.All(InDropbox(world, Id).ContainsKey), "The fixture was not synced");
        await world.Stop(); await world.Open();
    }

    // An old name is not due as long as no row has the number of what stood there: due without one, it would be deleted in Dropbox.
    private static async Task Held(TestHost world, params (string Path, long Number)[] items)
    {
        await foreach (var due in world.Store.Observed.DirtyKeysAsync(Id, default))
            foreach (var (path, number) in items)
                if (due.Key == PathNames.Key(path) && Local(world, path) == null)
                    Check.Require((await world.Store.Observed.PathsByLocalIdAsync(Id, [number], default)).Count != 0, "A moved item counted as deleted: " + path);
    }

    private static Task Record(TestHost world, IObservedStore store, int batch, IEnumerable<(string, bool)> paths, (Func<bool, string[]> Left, Action<IEnumerable<string>?> GiveBack)? round = null) =>
        StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, batch, world.Definition(Id), new(world.Definition(Id), DriveType.Fixed), Reports(paths), new(1, 1), world.Disk.Files, _ => true, ct, round: round));

    // The real observer: the first change is queued before it is attached, the second one comes when the first round has read its reports and has looked at nothing.
    // Returns the reason of a loss once everything is recorded.
    private static async Task<string?> Observe(TestHost world, Func<Task> look, Action change, Action during, EngineSettings? settings = null, Action? changed = null)
    {
        var pair = world.Definition(Id);
        var scope = new PathScope(pair, DriveType.Fixed);
        string? loss = null, failure = null;
        async Task Look()
        {
            try { await look(); }
            catch (Exception e) { failure ??= e.Message; throw; }
        }
        await using var observer = new ChangeObserver(new WatchedStore(world.Store.Observed, Look), settings ?? SettingsParser.Load(), world.Disk.Files);
        var start = observer.Head();
        await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, scope, null, ct)) { } });
        var before = observer.Head();
        change();
        Check.Require(observer.Head().NextUsn > before.NextUsn, "The fixture's change was not reported");
        var began = false;
        await StageLimit.Run("the observation is attached", ct => observer.AttachAsync(pair, () => {
            if (!began) { began = true; during(); }
            return scope;
        }, start, changed ?? (() => { }), (cause, _) => Volatile.Write(ref loss, cause), ct));
        await StageLimit.Run("everything is recorded", ct => observer.ReachedAsync(Id, observer.Head()).WaitAsync(ct));
        Check.Require(failure == null, failure ?? "");
        return Volatile.Read(ref loss);
    }

    // A folder is reported for its time. It is renamed before the look at it, and a new one takes its name: the look alone would take all it held for gone.
    internal static async Task RenamedBeforeLook(TestHost world)
    {
        const string old = "A", renamed = "B", file = "/f";
        await Synced(world, old + file);
        var number = Number(world, old + file);
        var loss = await Observe(world, () => Held(world, (old + file, number)), () => Directory.SetLastWriteTimeUtc(world.At(old), DateTime.UnixEpoch),
            () => { Directory.Move(world.At(old), world.At(renamed)); Directory.CreateDirectory(world.At(old)); });
        Check.Require(loss == null, "Lost the observation: " + loss);
        Check.Require(Local(world, renamed + file)?.FileId == number && Local(world, old + file) == null && Local(world, old) is { Size: >= 0 }, "The folder was not renamed in the store");
    }

    // A file leaves a renamed folder while that waits for its listing. The listing does not find it, and nothing the folder held has ended: the round begins again.
    // With room for four reports that round is recorded too, and one more report ends the observation as it does today.
    internal static async Task LeavesListedFolder(TestHost world, bool replaced, bool fourReports = false, bool oneMore = false)
    {
        const string old = "P", renamed = "Q", other = "R", file = "/f";
        await Synced(world, old + file, other + "/kept");
        var number = Number(world, old + file);
        bool left = false, made = false;
        var loss = await Observe(world, () => {
            if (!left && Local(world, renamed) is { Size: < 0 })
            {
                left = true;
                File.Move(world.At(renamed + file), world.At(other + file));
                if (replaced) File.WriteAllText(world.At(renamed + file), renamed);
            }
            return Held(world, (old + file, number));
        }, () => Directory.Move(world.At(old), world.At(renamed)), () => { }, fourReports ? SettingsParser.Load() with { StoreBatchRows = 4 } : null, () => {
            if (!oneMore || made) return;
            made = true;
            File.WriteAllText(world.At("one more"), old);
        });
        Check.Require(left, "The renamed folder was never unread");
        Check.Require(loss == (oneMore ? nameof(PairObservation.Pending) : null), "The observation ended otherwise than expected: " + loss);
        if (oneMore) return;
        Check.Require(Local(world, other + file)?.FileId == number && Local(world, old) == null && Local(world, old + file) == null, "The file was not found where it is now");
        Check.Require(Local(world, renamed) is { Size: >= 0 } && Local(world, renamed + file) != null == replaced, "The renamed folder was not read");
    }

    // A file went into a new folder, which is renamed after the write that has it as read and before its listing.
    internal static async Task NewFolderRenamed(TestHost world, bool replaced)
    {
        const string old = "x", folder = "N", renamed = "N2";
        await Synced(world, old);
        var number = Number(world, old);
        var moved = false;
        var loss = await Observe(world, () => {
            if (!moved && Local(world, folder) is { Size: >= 0 })
            {
                moved = true;
                Directory.Move(world.At(folder), world.At(renamed));
                if (replaced) Directory.CreateDirectory(world.At(folder));
            }
            return Held(world, (old, number));
        }, () => { Directory.CreateDirectory(world.At(folder)); File.Move(world.At(old), world.At(folder + "/x")); }, () => { });
        Check.Require(moved && loss == null, "The new folder was never read, or the observation was lost: " + loss);
        Check.Require(Local(world, renamed + "/x")?.FileId == number && Local(world, old) == null && Local(world, folder) != null == replaced, "The file was not found where it is now");
    }

    // An item is outside the pair when a round reads the reports, and it is back under another name before the look.
    internal static async Task BackFromOutside(TestHost world, bool inFolder)
    {
        const string old = "x", folder = "N", renamed = "N2";
        var target = inFolder ? renamed + "/x" : "b";
        await Synced(world, old);
        var number = Number(world, old);
        async Task Look()
        {
            await Held(world, (old, number));
            Check.Require(inFolder || (await world.Store.Observed.PathsByLocalIdAsync(Id, [number], default)).Count != 0, "No row has the number of the moved file");
        }
        var loss = await Observe(world, Look, () => {
            if (!inFolder) { File.Move(world.At(old), Outside(world)); File.WriteAllText(world.At(old), target); return; }
            // No round has watched this folder, so its way outside does not end the observation.
            Directory.CreateDirectory(world.At(folder));
            File.Move(world.At(old), world.At(folder + "/x"));
            Directory.Move(world.At(folder), Outside(world));
            Directory.CreateDirectory(world.At(folder));
        }, () => { if (inFolder) Directory.Move(Outside(world), world.At(renamed)); else File.Move(Outside(world), world.At(target)); });
        Check.Require(loss == null, "Lost the observation: " + loss);
        Check.Require(Local(world, target)?.FileId == number && Local(world, old) != null != inFolder, "The item was not found where it is now");
    }

    // The scan of one name begins during a round, and another item is moved to that name. The round may not read on: it stores the deletion that it has and leaves the move
    // to the round after the scan.
    internal static async Task MovedWhileScanned(TestHost world)
    {
        const string old = "x", target = "y", deleted = "u";
        await Synced(world, old, deleted);
        var pair = world.Definition(Id);
        var scope = new PathScope(pair, DriveType.Fixed);
        var number = Number(world, old);
        var store = new WatchedStore(world.Store.Observed, () => Held(world, (old, number)));
        await using var observer = new ChangeObserver(store, SettingsParser.Load(), world.Disk.Files);
        string? loss = null;
        LocalSeen? root = null;
        var running = false;
        var begun = new TaskCompletionSource<JournalPosition>(TaskCreationOptions.RunContinuationsAsynchronously);
        PathScope Rules()
        {
            if (!Volatile.Read(ref running) || begun.Task.IsCompleted) return scope;
            var head = observer.Head();
            root = observer.ReadRangeRoot(pair, target, false, scope, null);
            File.Move(world.At(old), world.At(target));
            begun.SetResult(head);
            return scope;
        }
        Task Attach(JournalPosition start) => StageLimit.Run("the observation is attached", ct => observer.AttachAsync(pair, Rules, start, () => { }, (cause, _) => Volatile.Write(ref loss, cause), ct));
        var first = observer.Head();
        await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, scope, null, ct)) { } });
        await Attach(first);
        Volatile.Write(ref running, true);
        File.Delete(world.At(deleted));
        var second = await StageLimit.Run("the scan begins", ct => begun.Task.WaitAsync(ct));
        var seen = new List<LocalSeen>();
        await StageLimit.Run("the name is scanned", async ct => { await foreach (var batch in observer.WalkAsync(pair, scope, root, ct)) seen.AddRange(batch.Seen); });
        Check.Require(Local(world, deleted) == null, "The deletion waited for a move that has nothing to do with it");
        Check.Require(Local(world, old)?.FileId == number, "Half of a move ended the old name");
        await StageLimit.Run("the scan is stored", async ct => {
            await using var listing = await store.OpenRepairAsync(Id, false, PathNames.Key(target), ct);
            await listing.AddLocalAsync(seen, ct);
            await listing.MergeAsync(true, false, ct);
        });
        await Attach(second);
        await StageLimit.Run("everything is recorded", ct => observer.ReachedAsync(Id, observer.Head()).WaitAsync(ct));
        Check.Require(loss == null, "Lost the observation: " + loss);
        Check.Require(Local(world, old) == null && Local(world, target)?.FileId == number, "The file was not moved in the store");
    }

    // A file left the pair. A scan of another name begins once the round has read that, and nothing more is reported: the move is whole, so the old name ends in this round
    // and does not wait for the scan, which is never stored here.
    internal static async Task LeftWhileScanned(TestHost world)
    {
        const string old = "x", scanned = "y";
        await Synced(world, old);
        var pair = world.Definition(Id);
        var scope = new PathScope(pair, DriveType.Fixed);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var start = observer.Head();
        await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, scope, null, ct)) { } });
        var before = observer.Head();
        File.Move(world.At(old), Outside(world));
        Check.Require(observer.Head().NextUsn > before.NextUsn, "The fixture's move was not reported");
        string? loss = null;
        var began = false;
        await StageLimit.Run("the observation is attached", ct => observer.AttachAsync(pair, () => {
            if (!began) { began = true; observer.ReadRangeRoot(pair, scanned, false, scope, null); }
            return scope;
        }, start, () => { }, (cause, _) => Volatile.Write(ref loss, cause), ct));
        Check.Require(began && Volatile.Read(ref loss) == null, "No scan began, or the observation was lost: " + loss);
        Check.Require(Local(world, old) == null, "A file that left the pair waits for a scan that has nothing to do with it");
    }

    // A watched folder is renamed, and its second half is not in the queue yet when the reports are read: before the first read, or while a round looks at the folder. The
    // real records are given to the observer one half at a time, as its own read does it. Nothing the folder held ends on the first half, however often the queue is empty.
    internal static async Task SecondHalfMissing(TestHost world, bool inRound)
    {
        const string old = "A", renamed = "B", file = "/f", deleted = "u";
        // linux/inotify.h IN_MOVED_FROM, IN_MOVED_TO and IN_MOVE_SELF.
        const uint movedFrom = 0x40, movedTo = 0x80, moveSelf = 0x800;
        await Synced(world, old + file, deleted);
        var number = Number(world, old + file);
        var pair = world.Definition(Id);
        var scope = new PathScope(pair, DriveType.Fixed);
        var store = new WatchedStore(world.Store.Observed, () => Held(world, (old + file, number)));
        await using var observer = new ChangeObserver(store, SettingsParser.Load(), world.Disk.Files);
        var start = observer.Head();
        await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, scope, null, ct)) { } });
        var pairs = (Dictionary<string, PairObservation>)typeof(ChangeObserver).GetField("pairs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(observer)!;
        var member = pairs[Id];
        List<byte[]> records = [];
        void Give(uint halves)
        {
            lock (pairs)
                foreach (var record in records.Where(r => (BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(sizeof(uint))) & halves) != 0))
                {
                    var bytes = record.AsSpan();
                    var reason = member.Queue.Decode(ref bytes, out var folder, out var leaf, out var isFolder, out var arrival, out var left);
                    Check.Require(reason == null, "Lost the observation: " + reason);
                    if (leaf != null) member.Pending[PathNames.Child(folder, leaf)] = (0, arrival, left, isFolder);
                }
        }
        void Rename()
        {
            Directory.Move(world.At(old), world.At(renamed));
            records = Records(member.Queue);
            Give(movedFrom);
            Check.Require(member.Queue.AwaitingDestination && member.Pending[old].Left, "The first half was not held");
        }
        File.Delete(world.At(deleted));
        if (inRound) Directory.SetLastWriteTimeUtc(world.At(old), DateTime.UnixEpoch);
        observer.Head(); // Takes these reports, so that the records of the rename come alone.
        Check.Require(member.Pending.ContainsKey(deleted) && member.Pending.ContainsKey(old) == inRound, "The fixture's changes were not reported");
        if (!inRound) Rename();
        string? loss = null;
        var began = false;
        await StageLimit.Run("the observation is attached", ct => observer.AttachAsync(pair, () => {
            if (inRound && !began) { began = true; Rename(); }
            return scope;
        }, start, () => { }, (cause, _) => Volatile.Write(ref loss, cause), ct));
        Check.Require(Local(world, old) is { Size: >= 0 } && Local(world, old + file)?.FileId == number, "The first half of a move ended the old name");
        Check.Require(!inRound || began && Local(world, deleted) == null, "A deletion waited for a move that has nothing to do with it");
        Give(movedTo | moveSelf);
        await StageLimit.Run("everything is recorded", ct => observer.ReachedAsync(Id, observer.Head()).WaitAsync(ct));
        Check.Require(Volatile.Read(ref loss) == null, "Lost the observation: " + loss);
        Check.Require(Local(world, renamed + file)?.FileId == number && Local(world, old) == null && Local(world, old + file) == null && Local(world, deleted) == null, "The folder was not renamed in the store");
    }

    // A new file is seen in a folder that is gone at a later look: it is not stored below nothing. A name there that cannot be read stays unread.
    internal static async Task GoneByLaterLook(TestHost world)
    {
        const string folder = "Q", seen = "Q/a";
        // Linux limits.h NAME_MAX is 255 bytes: the lookup of a longer name fails, which is no proof that nothing is there.
        var unread = folder + "/" + new string('x', 256);
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(world.At(folder));
        File.WriteAllText(world.At(seen), seen);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(Id, [world.Seen(folder)], null, ct));
        IEnumerable<(string, bool)> Reported()
        {
            yield return (seen, false);
            yield return (unread, false);
            Directory.Move(world.At(folder), Outside(world));
            yield return (folder, false);
        }
        await Record(world, world.Store.Observed, 1, Reported());
        Check.Require(Local(world, folder) == null && Local(world, seen) == null, "A file stayed in the store below a folder that is gone");
        Check.Require(Local(world, unread) is { Size: < 0 }, "A name that cannot be read counted as gone");
    }

    // A known file is reported, looked at and then moved into a new folder of the same round: what the look saw at the old name does not come back in the last write.
    internal static async Task MovedAfterLook(TestHost world)
    {
        const string old = "x", folder = "N", target = "N/x";
        await Synced(world, old);
        var number = Number(world, old);
        var original = InDropbox(world, Id)[old];
        Directory.CreateDirectory(world.At(folder));
        var moved = false;
        async Task Look()
        {
            if (!moved && Local(world, folder) is { Size: >= 0 }) { moved = true; File.Move(world.At(old), world.At(target)); }
            Check.Require(new[] { old, target }.Count(path => Local(world, path) is { Size: >= 0 } facts && facts.FileId == number) < 2, "The file was readable at both names");
            await Held(world, (old, number));
        }
        await Record(world, new WatchedStore(world.Store.Observed, Look), 1, [(old, false), (folder, true)]);
        await Look();
        Check.Require(moved && Local(world, old) == null && Local(world, target)?.FileId == number, "The file was not moved in the store");
        await world.Start(); await world.Settle();
        Check.Require(InDropbox(world, Id) is var now && now.GetValueOrDefault(target) == original && !now.ContainsKey(old), "The file lost its history in Dropbox");
    }

    // A round that may not read on: what is synced, what happened, the reported names, those that something was moved from without a read after it, all that something
    // was moved from, the names that wait for a later round, those that are gone now and where the first of these stands now.
    internal static readonly (string Name, string[] Files, Action<Func<string, string>> Change, string[] Reported, string[] Open, string[] Left, string[] Back, string[] Gone, string? Now)[] Waiting =
    [
        ("deletion beside an unknown name", ["u"], at => File.Delete(at("u")), ["u", "t"], ["t"], ["t"], [], ["u"], null),
        ("deletion beside a synced name", ["u", "t"], at => { File.Move(at("t"), at("../outside")); File.Delete(at("u")); }, ["u", "t"], ["t"], ["t"], ["t"], ["u"], null),
        ("found at its new name", ["x"], at => File.Move(at("x"), at("y")), ["x", "y", "t"], ["t"], ["t", "x"], [], ["x"], "y"),
        ("not found", ["x"], at => File.Move(at("x"), at("../outside")), ["x", "t"], ["t"], ["t", "x"], ["x"], [], null),
        ("in a folder that moved on", ["x", "N/kept"], at => { File.Move(at("x"), at("N/x")); Directory.Move(at("N"), at("../outside")); }, ["x", "N/x", "N"], ["N"], ["N", "x"], ["N", "x"], [], null),
        ("folder deleted after its file left", ["A/f"], at => { File.Move(at("A/f"), at("../outside")); Directory.Delete(at("A")); }, ["A/f", "A"], ["A/f"], ["A/f"], ["A", "A/f"], [], null),
        ("everything was read", ["x"], at => File.Move(at("x"), at("../outside")), ["x"], [], ["x"], [], ["x"], null),
    ];

    internal static async Task WaitsUnlessFound(TestHost world, int row)
    {
        var (_, files, change, reported, open, left, expected, gone, now) = Waiting[row];
        await Synced(world, files);
        var numbers = files.ToDictionary(file => file, file => Number(world, file));
        change(world.At);
        var back = new List<string>();
        (Func<bool, string[]>, Action<IEnumerable<string>?>) round = (all => all ? left : open, names => back.AddRange(names ?? reported));
        await Record(world, world.Store.Observed, 1, reported.Select(path => (path, false)), round);
        Check.Require(back.Order(StringComparer.Ordinal).SequenceEqual(expected), "These names wait for a later round: " + string.Join(", ", back));
        Check.Require(expected.All(path => Local(world, path) != null), "A name that waits was ended");
        Check.Require(gone.All(path => Local(world, path) == null), "A name that is gone still stands");
        if (now == null) return;
        Check.Require(Local(world, now) is { Size: >= 0 } facts && facts.FileId == numbers[gone[0]], "The moved file does not stand at its new name with its number");
        Check.Require((await world.Store.Observed.MovedOutAsync(Id, [PathNames.Key(gone[0])], default)).Contains(PathNames.Key(gone[0])), "The old name is due as a deletion, not as a move");
    }

    // A synced file went into a new folder with files that were never sent, and that folder is renamed. The unsent items are stored at the new name in parts before
    // the old one ends, or, where the new name was another folder, in the write that ends it.
    internal static async Task RenamedWithUnsent(TestHost world, bool taken)
    {
        const string old = "x", folder = "N", renamed = "N2";
        const int batch = 2;
        string[] unsent = ["/1", "/2", "/3", "/4", "/5"], items = [.. unsent, "/x"];
        await Synced(world, taken ? [old, renamed + "/kept"] : [old]);
        var number = Number(world, old);
        Directory.CreateDirectory(world.At(folder));
        foreach (var item in unsent) File.WriteAllText(world.At(folder + item), item);
        File.Move(world.At(old), world.At(folder + "/x"));
        var numbers = items.Select(item => Number(world, folder + item)).ToArray();
        var parts = new List<int>();
        int? atEnd = null;
        var moved = false;
        async Task Look()
        {
            await Held(world, (old, number));
            if (!moved) return;
            var stored = items.Zip(numbers).Count(item => Local(world, renamed + item.First) is { Size: < 0 } unread && unread.FileId == item.Second);
            if (Local(world, folder) == null) atEnd ??= stored;
            else if (stored != 0 && (parts.Count == 0 || parts[^1] != stored)) parts.Add(stored);
        }
        var store = new WatchedStore(world.Store.Observed, Look);
        await Record(world, store, batch, [(old, false), (folder, true)]);
        Check.Require(items.All(item => Local(world, folder + item) is { Size: >= 0 }), "The new folder was not read");
        if (taken) Directory.Move(world.At(renamed), Outside(world));
        Directory.Move(world.At(folder), world.At(renamed));
        moved = true;
        await Record(world, store, batch, [(folder, false), (renamed, true)]);
        int[] expected = taken ? [] : [batch, 2 * batch, 3 * batch];
        Check.Require(parts.SequenceEqual(expected), "Stored at the new name while the old one stood: " + string.Join(", ", parts));
        Check.Require(atEnd == items.Length, "The write that ended the old name left out some of its items: " + atEnd);
        Check.Require(items.Zip(numbers).All(item => Local(world, renamed + item.First) is { Size: >= 0 } now && now.FileId == item.Second), "The renamed folder was not read");
        Check.Require(!taken || Local(world, renamed + "/kept") == null, "A file of the folder that had the name before is still stored");
    }

    // A never synced folder with a left-out folder and an ignored file in it is renamed. Neither gets an unread row at the new name: that would hold back the deletion of
    // a file that later comes out of the left-out folder and is synced.
    internal static async Task RenamedWithHidden(TestHost world)
    {
        const string folder = "N", renamed = "N2", unsent = "/a", leftOut = "/E", hidden = "/E/f", ignored = "/hide-after-seeding", target = "z";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(world.At(folder + leftOut));
        foreach (var file in new[] { unsent, hidden, ignored }) File.WriteAllText(world.At(folder + file), file);
        // The phone knew all of it before the rules hid a part.
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(Id, [.. new[] { "", unsent, leftOut, hidden, ignored }.Select(item => world.Seen(folder + item))], null, ct));
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(Id, rules => rules with { FirstSyncs = [], Exclusions = [new(folder + leftOut)], Ignores = [new(IgnoreRule.KindName.FileName, PathNames.Name(ignored))] }, ct));
        Check.Require(Local(world, folder + hidden) != null && Local(world, folder + ignored) != null, "The fixture's hidden files were not recorded");
        Directory.Move(world.At(folder), world.At(renamed));
        var store = new WatchedStore(world.Store.Observed, () => {
            Check.Require(Local(world, renamed + hidden) == null && Local(world, renamed + ignored) == null, "A hidden file was stored at the new name");
            return Task.CompletedTask;
        });
        await Record(world, store, 1, [(folder, false), (renamed, true)]);
        Check.Require(world.Definition(Id).Rules.Exclusions.Select(e => e.Path).SequenceEqual([renamed + leftOut]), "The exclusion did not go along");
        Check.Require(Local(world, renamed + leftOut) is { Size: >= 0 } && Local(world, renamed + unsent) is { Size: >= 0 }, "The renamed folder was not read");

        File.Move(world.At(renamed + hidden), world.At(target));
        var number = Number(world, target);
        await world.Start(); await world.Settle();
        Check.Require(Row(world, target)?.Base?.LocalFileId == number && InDropbox(world, Id).ContainsKey(target), "The file that came out of the left-out folder was not sent");
        await world.Stop(); await world.Open(); // Not started: the check itself records.
        File.Delete(world.At(target));
        await Record(world, world.Store.Observed, 1, [(target, false)]);
        var due = new List<string>();
        await foreach (var row in world.Store.Observed.DirtyKeysAsync(Id, default)) due.Add(row.Key);
        Check.Require(due.Contains(PathNames.Key(target)) && (await world.Store.Observed.MovedOutAsync(Id, [PathNames.Key(target)], default)).Count == 0, "A real deletion is held back");
        await world.Start(); await world.Settle();
        Check.Require(!InDropbox(world, Id).ContainsKey(target), "The deleted file is still in Dropbox");
    }

    // A synced item goes into a new folder, which is then renamed: a folder before anything of it is moved in Dropbox, or a file once that move is done there. Then the
    // new folder is synced itself, and its old name may be due only as a move that the store can match, never as a deletion.
    internal static async Task RenamedAgain(TestHost world, bool sent)
    {
        const string folder = "N", renamed = "N2";
        string item = sent ? "x" : "D", file = sent ? item : item + "/f";
        await Synced(world, file);
        (string, long)[] numbers = [(item, Number(world, item)), (file, Number(world, file))];
        var original = InDropbox(world, Id);
        var again = false;
        async Task Look()
        {
            await Held(world, numbers);
            if (!sent || !again) return;
            var old = PathNames.Key(folder + "/" + file);
            await foreach (var due in world.Store.Observed.DirtyKeysAsync(Id, default))
                if (due.Key == old && Local(world, folder + "/" + file) == null)
                    Check.Require((await world.Store.Observed.MovedOutAsync(Id, [old], default)).Contains(old), "The file was due as a deletion, not as a move");
        }
        Directory.CreateDirectory(world.At(folder));
        if (sent) File.Move(world.At(item), world.At(folder + "/" + item)); else Directory.Move(world.At(item), world.At(folder + "/" + item));
        await Record(world, new WatchedStore(world.Store.Observed, Look), 1, [(item, false), (folder, true)]);
        string? parent = null;
        if (sent)
        {
            await world.Start(); await world.Settle();
            await world.Stop(); await world.Open();
            parent = InDropbox(world, Id).GetValueOrDefault(folder);
            Check.Require(parent != null && Row(world, folder)?.Base?.LocalFileId == Number(world, folder), "The fixture's folder has no last sync of its own");
            Check.Require(Row(world, folder + "/" + file)?.Base != null && InDropbox(world, Id).GetValueOrDefault(folder + "/" + file) == original[file], "The fixture's move is not done in Dropbox");
        }
        Directory.Move(world.At(folder), world.At(renamed));
        again = true;
        await Record(world, new WatchedStore(world.Store.Observed, Look), 1, [(folder, false), (renamed, true)]);
        await Look();
        Check.Require(Local(world, renamed + "/" + file) is { Size: >= 0 } now && now.FileId == numbers[1].Item2 && Local(world, folder) == null, "The renamed folder was not read");
        await world.Start(); await world.Settle();
        var after = InDropbox(world, Id);
        Check.Require(after.GetValueOrDefault(renamed + "/" + file) == original[file] && !after.ContainsKey(folder), "The file lost its history in Dropbox: " + string.Join(", ", after.Keys));
        Check.Require(!sent || after[renamed] == parent, "The folder was not renamed as a whole in Dropbox");
    }
}
