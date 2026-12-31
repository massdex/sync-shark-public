using System.Buffers.Binary;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using static SyncShark.Android.Tests.StageLimit;

namespace SyncShark.Android.Tests;

/// <summary>Moves folders under the real observer on the emulator's shared storage, without a recovery walk.</summary>
internal static class ObserverMoveTests
{
    // Reports a loss from before the first walk on, so one during the walk counts too.
    private static async Task<PairDef> Walk(ChangeObserver observer, TestStorage disk, string root, Action<string> lost, string id = "pair")
    {
        var pair = disk.Pair(id, root, "", new([], []), "", "");
        observer.ObservationLost += (_, reason, _) => lost(reason);
        await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, ct)) { } });
        return pair;
    }

    // A watched folder that leaves the root takes its watch along; what changes in it from then on is no longer the pair's.
    internal static async Task MoveOutside(Context context)
    {
        using var disk = new TestStorage(context);
        var root = Directory.CreateDirectory(Path.Combine(disk.Root, "root")).FullName;
        var source = Path.Combine(root, "parent", "before");
        Directory.CreateDirectory(Path.Combine(source, "child"));
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        string? loss = null;
        await Walk(observer, disk, root, reason => loss = reason);
        Directory.Move(source, Path.Combine(disk.Root, "after"));
        observer.Head();
        Check.Require(loss != null, "A folder moved out of the pair kept its watch");
    }

    // The kernel may put other changes between the two halves of a rename. The real records of a move and of a sibling's change are read in
    // that order, so every run has the interleaving instead of waiting for a race to produce it.
    internal static Task SiblingsDuringMoves(Context context)
    {
        const string first = "first", second = "second", child = "/child", leaf = "/leaf";
        // linux/inotify.h IN_MOVED_FROM, IN_MOVED_TO and IN_MOVE_SELF.
        const uint movedFrom = 0x40, movedTo = 0x80, moveSelf = 0x800;
        using var disk = new TestStorage(context);
        string At(string path) => Path.Combine(disk.Root, path);
        Directory.CreateDirectory(At(first + child));
        using var queue = new InotifyQueue(disk.Root, SettingsParser.Load().JournalPageBufferBytes);
        foreach (var folder in new[] { "", first, first + child })
            Check.Require(queue.Watch(folder, out _, out var refused) && refused == null, "The fixture could not watch " + folder);
        Directory.Move(At(first), At(second));
        File.WriteAllText(At("sibling"), first);
        var records = Records(queue);
        static uint Mask(byte[] row) => BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(sizeof(uint)));
        string? Decoded(byte[] row)
        {
            var bytes = row.AsSpan();
            var loss = queue.Decode(ref bytes, out var folder, out var name, out _, out _, out _);
            Check.Require(loss == null, "Lost the observation: " + loss);
            return name == null ? null : PathNames.Child(folder, name);
        }
        var siblings = records.Where(r => (Mask(r) & (movedFrom | movedTo | moveSelf)) == 0).ToArray();
        Check.Require(siblings.Length != 0, "The sibling's change made no record");
        Check.Require(Decoded(records.Single(r => (Mask(r) & movedFrom) != 0)) == first && queue.AwaitingDestination, "The departure was not held");
        foreach (var row in siblings) Check.Require(Decoded(row) == "sibling" && queue.AwaitingDestination, "A sibling's change between the halves was misread");
        Check.Require(Decoded(records.Single(r => (Mask(r) & movedTo) != 0)) == second && !queue.AwaitingDestination, "The arrival did not end the move");
        foreach (var row in records.Where(r => (Mask(r) & moveSelf) != 0)) Check.Require(Decoded(row) == null, "The moved folder's own record was misread");
        File.WriteAllText(At(second + child + leaf), leaf);
        Check.Require(Records(queue).Select(Decoded).Contains(second + child + leaf), "The moved subtree lost its names");
        return Task.CompletedTask;
    }

    // The names reported by all queued records, and why the observation is lost, if it is.
    private static List<string> Names(InotifyQueue queue, out string? loss)
    {
        var names = new List<string>();
        loss = null;
        foreach (var record in Records(queue))
        {
            var bytes = record.AsSpan();
            if ((loss = queue.Decode(ref bytes, out var folder, out var name, out _, out _, out _)) != null) break;
            if (name != null) names.Add(PathNames.Child(folder, name));
        }
        return names;
    }

    // The two steps of the app's own capitals-only rename are read after both, or also between them. Real moves, so storage that does not fold capitals has them too.
    internal static Task OwnRenameRead(Context context, bool between)
    {
        const string old = "photos", hop = "passing", final = "Photos", sub = "/sub", leaf = "/leaf";
        using var disk = new TestStorage(context);
        string At(string path) => Path.Combine(disk.Root, path);
        Directory.CreateDirectory(At(old + sub));
        using var queue = Watching(disk, "", old, old + sub);
        queue.OwnRename = (At(hop), At(final));
        Directory.Move(At(old), At(hop));
        string? loss = null;
        if (between) Names(queue, out loss);
        Check.Require(loss == null, "Lost between the steps: " + loss);
        Directory.Move(At(hop), At(final));
        Names(queue, out loss);
        Check.Require(loss == null, "Lost after both steps: " + loss);
        File.WriteAllText(At(final + sub + leaf), leaf);
        Check.Require(Names(queue, out loss).Contains(final + sub + leaf) && loss == null, "The renamed subtree lost its names: " + loss);
        return Task.CompletedTask;
    }

    internal enum Taken { None, Hop, Final }

    // The user moves the folder away after the first step, and another folder can take one of the two names: that is no rename of the app's.
    internal static Task OwnRenameTakenOver(Context context, Taken taken)
    {
        const string old = "photos", hop = "passing", final = "Photos", away = "away";
        using var disk = new TestStorage(context);
        string At(string path) => Path.Combine(disk.Root, path);
        Directory.CreateDirectory(At(old));
        var number = LocalInventory.Read(At(old))!.FileId;
        using var queue = Watching(disk, "", old);
        queue.OwnRename = (At(hop), At(final));
        Directory.Move(At(old), At(hop));
        Directory.Move(At(hop), At(away));
        if (taken != Taken.None) Directory.CreateDirectory(At(taken == Taken.Hop ? hop : final));
        Check.Require(LocalInventory.Read(At(away))!.FileId == number && (LocalInventory.Read(At(hop)) != null) == (taken == Taken.Hop) &&
            (LocalInventory.Read(At(final)) != null) == (taken == Taken.Final), "The fixture did not move the folder away");
        Names(queue, out var loss);
        Check.Require(loss == "MapMove", "The user's move was taken for the app's rename: " + loss);
        return Task.CompletedTask;
    }

    private static InotifyQueue Watching(TestStorage disk, params string[] folders)
    {
        var queue = new InotifyQueue(disk.Root, SettingsParser.Load().JournalPageBufferBytes);
        foreach (var folder in folders)
            Check.Require(queue.Watch(folder, out _, out var refused) && refused == null, "The fixture could not watch " + folder);
        return queue;
    }

    // Renames a folder as a change of its capitals in Dropbox does. Storage that does not fold capitals has no such rename: the test fails there and says so.
    internal static void RenameCapitals(LocalWrites files, PairDef pair, string from, string to)
    {
        var target = Path.Combine(pair.LocalRoot, to);
        Check.Require(Directory.Exists(target), "capitals rename not covered on this storage");
        files.Move(pair, from, to, files.Read(pair, from), caseOnly: true);
        Check.Require(Directory.EnumerateDirectories(Path.GetDirectoryName(target)!).Contains(target), "The folder kept its old capitals");
    }

    // A watch with another spelling than the folder has now does not take part in the next move, which then loses the observation.
    internal static void RequireSpelling(ChangeObserver observer, string folder, Func<string?> loss)
    {
        var moved = folder + " moved";
        foreach (var (from, to) in new[] { (folder, moved), (moved + "/sub", moved + "/below") })
        {
            Check.Require(loss() == null, "Lost by the rename: " + loss());
            Directory.Move(from, to);
            observer.Head();
            Check.Require(loss() == null, "A watch kept an old spelling: " + loss());
        }
    }

    // No pump runs, so the end of the rename reads its reports, in both pairs that have the folder.
    internal static async Task OwnRenameFollowed(Context context, bool twice)
    {
        const string old = "photos", final = "Photos", again = "PHOTOS";
        using var disk = new TestStorage(context);
        var inner = Path.Combine(disk.Root, "inner");
        Directory.CreateDirectory(Path.Combine(inner, old, "sub"));
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        string? loss = null;
        var pair = await Walk(observer, disk, inner, reason => loss ??= reason, "inner");
        await Walk(observer, disk, disk.Root, _ => { }, "outer");
        RenameCapitals(disk.Files, pair, old, final);
        if (twice) RenameCapitals(disk.Files, pair, final, again);
        RequireSpelling(observer, Path.Combine(inner, twice ? again : final), () => loss);
    }

    // The walk of a watched tree has read the folder's old spelling and enters it after the rename.
    internal static async Task OwnRenameDuringWalk(Context context)
    {
        const string above = "a/b/c", old = above + "/photos", final = above + "/Photos", moved = above + "/moved", child = moved + "/sub/child";
        using var disk = new TestStorage(context);
        Directory.CreateDirectory(Path.Combine(disk.Root, old, "sub"));
        await using var store = await StageLimit.Run("the store opens", ct => Db.OpenAsync(Path.Combine(disk.State, "fixture.db"), disk.Files, ct));
        // Four rows end the first batch at the folder, before the walk enters it. Four unread reports are too many, so the rename's three are recorded first.
        await using var observer = new ChangeObserver(store.Observed, SettingsParser.Load() with { StoreBatchRows = 4 }, disk.Files);
        var start = observer.Head();
        string? loss = null;
        var pair = await Walk(observer, disk, disk.Root, reason => Volatile.Write(ref loss, reason));
        await StageLimit.Run("the store takes the pair", ct => store.Pairs.AddAsync(pair, ct));
        var scope = new PathScope(pair, DriveType.Fixed);
        await StageLimit.Run("the folder is walked again", async ct => {
            var renamed = false;
            await foreach (var batch in observer.WalkAsync(pair, scope, null, ct))
            {
                if (renamed) continue;
                Check.Require(batch.Seen.Last().Path == old, "The first batch does not end at the folder");
                RenameCapitals(disk.Files, pair, old, final);
                renamed = true;
            }
            Check.Require(renamed, "The walk had no batch");
        });
        await StageLimit.Run("the observation is attached", ct => observer.AttachAsync(pair, () => scope, start, () => { }, (cause, _) => Volatile.Write(ref loss, cause), ct));
        Check.Require(Volatile.Read(ref loss) == null, "Lost by the rename: " + loss);
        Directory.Move(Path.Combine(disk.Root, final), Path.Combine(disk.Root, moved));
        File.WriteAllText(Path.Combine(disk.Root, child), child);
        await Until(child + " recorded", () => Volatile.Read(ref loss) != null || store.Pairs.Find(pair.Id, PathNames.Key(child))?.Local != null);
        Check.Require(Volatile.Read(ref loss) == null, "A watch kept an old spelling: " + loss);
    }

    // Once a rename has ended, also when reading its reports failed in one pair, the same two steps made by the user are not the app's.
    internal static async Task OwnRenameForgotten(Context context, bool fails)
    {
        const string old = "photos", final = "Photos", failed = "failed";
        using var disk = new TestStorage(context);
        var inner = Path.Combine(disk.Root, "inner");
        foreach (var name in new[] { old, "leaves" }) Directory.CreateDirectory(Path.Combine(inner, name));
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        string? loss = null;
        observer.ObservationLost += (id, reason, _) => { if (id == failed) throw new InvalidOperationException(id); loss = reason; };
        // The outer pair is read first, so nothing of the rename waits in it when the inner one fails.
        var pair = await Walk(observer, disk, disk.Root, _ => { }, "outer");
        await Walk(observer, disk, inner, _ => { }, failed);
        if (fails) Directory.Move(Path.Combine(inner, "leaves"), Path.Combine(disk.Root, "left"));
        var thrown = false;
        try { RenameCapitals(disk.Files, pair, "inner/" + old, "inner/" + final); }
        catch (InvalidOperationException e) when (e.Message == failed) { thrown = true; }
        Check.Require(thrown == fails && loss == null, "The rename did not end as arranged: " + loss);
        if (!fails) observer.Detach(failed);
        string folder = Path.Combine(inner, final), hop = Path.Combine(inner, disk.Files.CaseRename.HopName(final));
        Directory.Move(folder, hop);
        Directory.Move(hop, folder);
        observer.Head();
        Check.Require(loss != null, "The app's rename was still remembered after its end");
    }

    // A rename that fails at its first step ends while a later one runs: the later one is still known when its reports are read.
    internal static async Task LaterRenameKept(Context context)
    {
        const string old = "photos", final = "Photos", laterOld = "music", laterFinal = "Music";
        using var disk = new TestStorage(context);
        string At(string path) => Path.Combine(disk.Root, path);
        foreach (var name in new[] { old, laterOld + "/sub" }) Directory.CreateDirectory(At(name));
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        string? loss = null;
        var pair = await Walk(observer, disk, disk.Root, reason => Volatile.Write(ref loss, reason));
        // Made after the walk, which would ask the store about a file with such a name.
        File.WriteAllText(At(disk.Files.CaseRename.HopName(final)), "taken");
        using ManualResetEventSlim begun = new(), ended = new();
        Task? later = null;
        // Called after the observer, which joined at the walk.
        disk.Files.FolderCaseRename += (_, path, running) => {
            if (!running) return;
            if (path == At(laterFinal)) { begun.Set(); Check.Require(ended.Wait(Check.HangLimit), "The first rename did not end"); return; }
            later = Task.Run(() => RenameCapitals(disk.Files, pair, laterOld, laterFinal));
            Check.Require(begun.Wait(Check.HangLimit), "The later rename did not begin");
        };
        var refused = false;
        try { RenameCapitals(disk.Files, pair, old, final); }
        catch (ChangedUnderneathException) { refused = true; }
        ended.Set();
        Check.Require(refused && later != null, "The first rename took a name that is not free");
        await later!.WaitAsync(Check.HangLimit);
        RequireSpelling(observer, At(laterFinal), () => Volatile.Read(ref loss));
    }

    // A queued departure is told as a loss as soon as it is read. Only a capitals-only rename reads another pair's queue, and only that of a pair with the folder.
    internal static async Task OtherQueueRead(Context context, bool covers, bool capitals)
    {
        const string old = "photos", other = "other", leaves = "leaves";
        using var disk = new TestStorage(context);
        string At(string path) => Path.Combine(disk.Root, path);
        string root = At(covers ? "outer" : other), inner = At("outer/inner");
        foreach (var folder in new[] { Path.Combine(inner, old), Path.Combine(root, leaves) }) Directory.CreateDirectory(folder);
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        var read = false;
        observer.ObservationLost += (id, _, _) => read |= id == other;
        var pair = await Walk(observer, disk, inner, _ => { }, "inner");
        await Walk(observer, disk, root, _ => { }, other);
        Directory.Move(Path.Combine(root, leaves), At("left"));
        if (capitals) RenameCapitals(disk.Files, pair, old, "Photos");
        else disk.Files.Move(pair, old, "album", disk.Files.Read(pair, old), caseOnly: false);
        Check.Require(read == (covers && capitals), "The other pair's queue was read: " + read);
        observer.Head();
        Check.Require(read, "The other pair's departure was never queued");
    }

    // The real records of a deleted and of a moved file: only the moved one left its name for another.
    internal static Task OnlyMovesLeave(Context context)
    {
        const string deleted = "deleted", moved = "moved";
        using var disk = new TestStorage(context);
        foreach (var name in new[] { deleted, moved }) File.WriteAllText(Path.Combine(disk.Root, name), name);
        using var queue = new InotifyQueue(disk.Root, SettingsParser.Load().JournalPageBufferBytes);
        Check.Require(queue.Watch("", out _, out var refused) && refused == null, "The fixture could not watch its folder");
        File.Delete(Path.Combine(disk.Root, deleted));
        File.Move(Path.Combine(disk.Root, moved), Path.Combine(disk.Root, "after"));
        List<string?> names = [], departed = [];
        foreach (var record in Records(queue))
        {
            var bytes = record.AsSpan();
            var loss = queue.Decode(ref bytes, out _, out var name, out _, out _, out var left);
            Check.Require(loss == null, "Lost the observation: " + loss);
            names.Add(name);
            if (left) departed.Add(name);
        }
        Check.Require(names.Contains(deleted) && departed.SequenceEqual([moved]), "These names were left by a move: " + string.Join(", ", departed));
        return Task.CompletedTask;
    }

    // The kind counts only for a name that cannot be read. Of these reports only an arrival says that it is a folder.
    internal static IEnumerable<(string Path, bool Arrival, bool IsFolder)> Reports(IEnumerable<(string Path, bool Arrival)> round) =>
        round.Select(report => (report.Path, report.Arrival, report.Arrival));

    // Copies of every record the kernel has queued: the queue's buffer is reused by the next read.
    internal static List<byte[]> Records(InotifyQueue queue)
    {
        const int header = 4 * sizeof(uint);
        var records = new List<byte[]>();
        while (true)
        {
            Check.Require(queue.Read(out var bytes), nameof(queue.Read));
            if (bytes.IsEmpty) return records;
            while (!bytes.IsEmpty)
            {
                int size = header + BinaryPrimitives.ReadInt32LittleEndian(bytes[(header - sizeof(uint))..]);
                records.Add(bytes[..size].ToArray());
                bytes = bytes[size..];
            }
        }
    }

    internal static async Task PartialRejoin(Context context, string name, string? local)
    {
        await using var world = new TestHost(context);
        const string id = "pair", ancestor = "excluded";
        string requested = ancestor + "/" + name, chosen = requested + "/chosen";
        var pair = await world.OpenExcluded(id, ancestor);
        world.Accounts[id].User.CreateFolder(PathNames.RootedDropboxPath(pair.RemoteRoot, chosen));
        world.Accounts[id].User.CreateFolder(PathNames.RootedDropboxPath(pair.RemoteRoot, requested + "/remote"));
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, ancestor));
        if (local != null) Directory.CreateDirectory(Path.Combine(pair.LocalRoot, ancestor, local, "sibling"));
        var exact = Directory.Exists(Path.Combine(pair.LocalRoot, requested));
        var alternate = requested.Normalize(System.Text.NormalizationForm.FormD);
        var decomposed = !exact && alternate != requested && Directory.Exists(Path.Combine(pair.LocalRoot, alternate));
        var branch = exact ? "exact C" : decomposed ? "C/D" : "proved absence";
        world.Line($"Partial rejoin: {requested} ({branch})");
        if (!exact)
        {
            var selected = ((ILocalFiles)world.Disk.Files).ResolveFolder(pair, requested);
            Check.Require(decomposed ? selected?.Path == alternate && selected.Facts is { IsFolder: true } :
                selected == new LocalSeen(requested, null), $"Wrong folder result ({branch})");
        }
        await world.Save(id, chosen, FolderStateChange.Synced);
        var rules = world.Definition(id).Rules;
        Check.Require(rules.FirstSyncs.Any(r => r.Path == ancestor) && !rules.ExcludedPaths().Covers(PathNames.Key(chosen)) &&
            rules.Exclusions.Any(e => e.Path == requested + "/remote") &&
            rules.Exclusions.Any(e => e.Path == requested + "/sibling") == (exact || decomposed),
            $"Wrong partial rejoin exclusions ({branch})");
    }

    internal static async Task ScopedSpelling(Context context)
    {
        await using var world = new TestHost(context);
        const string id = "pair", folder = "i\u0307", child = folder + "/child";
        await world.Open();
        await world.Add(id);
        var pair = world.Definition(id);
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, folder));
        var full = Path.Combine(pair.LocalRoot, child);
        File.WriteAllText(full, child);
        await world.Start();
        await world.Settle();
        var cloud = world.Accounts[id];
        var remote = PathNames.RootedDropboxPath(pair.RemoteRoot, child);
        var before = (await cloud.ReadOneAsync(remote, default)).Facts;
        var original = world.Disk.Files.Read(pair, child);
        await world.Save(id, folder, FolderStateChange.NotSynced);
        await world.Save(id, folder, FolderStateChange.Synced);
        await world.Settle();
        Check.Require(before?.Rev != null && (await cloud.ReadOneAsync(remote, default)).Facts == before &&
            original != null && world.Store.Pairs.Find(id, PathNames.Key(child))?.Local == original &&
            world.Definition(id).Rules.FirstSyncs.Count == 0 && File.ReadAllText(full) == child, "Range deleted or re-added child");
        File.WriteAllText(Path.Combine(pair.LocalRoot, "unrelated"), id);
        await world.Settle();
        Check.Require((await cloud.ReadOneAsync(pair.RemoteRoot + "/unrelated", default)).Facts != null, "Range stopped notifications");
    }

    internal static async Task AttachedReader(Context context)
    {
        await using var world = new TestHost(context);
        using var deadline = new CancellationTokenSource(Check.HangLimit);
        await world.Open().WaitAsync(deadline.Token);
        const string id = "pair";
        await world.Add(id).WaitAsync(deadline.Token);
        var pair = world.Definition(id);
        await using ILocalObserver observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var scope = new PathScope(pair, DriveType.Fixed);
        var start = observer.Head();
        await foreach (var _ in observer.WalkAsync(pair, scope, null, deadline.Token)) { }
        Thread? asking = null;
        string? loss = null;
        // The reader asks for the scope once for each batch, on its own thread.
        await observer.AttachAsync(pair, () => { Volatile.Write(ref asking, Thread.CurrentThread); return scope; }, start, () => { },
            (cause, _) => Volatile.Write(ref loss, cause), deadline.Token).WaitAsync(deadline.Token);
        async Task<Thread> Arrival(string leaf)
        {
            var source = Path.Combine(world.Disk.Root, leaf);
            File.WriteAllText(source, leaf);
            File.Move(source, Path.Combine(pair.LocalRoot, leaf));
            await Until(leaf + " recorded", () => Volatile.Read(ref loss) != null || world.Store.Pairs.Find(id, PathNames.Key(leaf))?.Local != null);
            await observer.ReachedAsync(id, observer.Head()).WaitAsync(deadline.Token);
            Check.Require(Volatile.Read(ref loss) == null, "Lost observation: " + loss);
            return Volatile.Read(ref asking)!;
        }
        var original = await Arrival("first");
        var reader = await Arrival("second");
        Check.Require(!reader.IsThreadPoolThread, "Native poll borrowed a pool worker");
        Check.Require(reader == original, "Native poll changed threads between batches");
        // Everything is recorded, so the reader is in its native wait or about to enter it.
        observer.Detach(id);
        Check.Require(reader.Join(Check.HangLimit), "Detached reader did not exit");
    }

    // Android allows a backslash in a name, Dropbox does not: such an item gets its notice and is not sent, and both go when it is deleted.
    internal static async Task RefusedName(TestHost world, bool folder)
    {
        const string id = "pair", refused = @"a\b", ordinary = "ordinary", later = "later";
        await world.Open(); await world.Add(id);
        var root = world.Definition(id).RemoteRoot;
        var item = folder ? refused + "/item" : refused;
        ItemRow? Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(RelativePaths.StoredPath(path)));
        string? Notice() => world.Store.Pairs.VisibleNotice(id, RelativePaths.StoredPath(refused))?.LastError;
        async Task Sent(string name)
        {
            File.WriteAllText(world.At(name), name);
            await Until(name + " sent", () => world.Accounts[id].Snapshot(root).Entries.Any(e => e.Path == root + "/" + name));
        }
        await world.Start(); await world.Settle();
        if (folder) Directory.CreateDirectory(world.At(refused));
        File.WriteAllText(world.At(item), item);
        await Sent(ordinary);
        await Until("notice of the refused name", () => Notice() == nameof(TextKey.FailNameForbidden));
        File.AppendAllText(world.At(item), item);
        await Sent(later); // Recorded after the change before it.
        Check.Require(Row(item)?.Local != null && Row(refused)?.Local != null, "The next change of an item with a refused name forgot it");
        await Until("the notice stays", () => Notice() == nameof(TextKey.FailNameForbidden));
        Check.Require(world.Accounts[id].Snapshot(root).Entries.Length == 2, "Something with a refused name was sent");
        if (folder) Directory.Delete(world.At(refused), true); else File.Delete(world.At(refused));
        await Until("the deleted item and its notice are gone", () => Row(item) == null && Row(refused) == null && Notice() == null);
    }

    // While an item with a refused name stands, every other change goes on in both directions, also after a restart and after a Repair of the user. The item
    // is changed only at first: later it would be recorded again, which hides that a start or a Repair forgot it.
    internal static async Task RefusedNameStopsNothing(TestHost world, bool folder)
    {
        const string id = "pair", refused = @"a\b";
        await world.Open(); await world.Add(id);
        var item = folder ? refused + "/item" : refused;
        var root = world.Definition(id).RemoteRoot;
        HashSet<string> others = [];
        bool Known(string path) => world.Store.Pairs.Find(id, PathNames.Key(RelativePaths.StoredPath(path)))?.Local != null;
        async Task OthersGoOn(string when)
        {
            string sent = "sent " + when, came = "came " + when;
            File.WriteAllText(world.At(sent), sent);
            await Until(sent, () => InDropbox(world, id).ContainsKey(sent));
            world.Accounts[id].User.Create(root + "/" + came, [1]);
            await Until(came, () => File.Exists(world.At(came)));
            await world.Settle();
            others.UnionWith([root + "/" + sent, root + "/" + came]);
            var ever = world.Accounts[id].Snapshot(root, includeDeleted: true).Entries;
            Check.Require(ever.All(e => e.Facts != null) && others.SetEquals(ever.Select(e => e.Path)), "Dropbox did not get and keep just the other files " + when);
            Check.Require(Known(refused) && Known(item), "The item with a refused name was forgotten " + when);
            Check.Require(world.Store.Pairs.VisibleNotice(id, RelativePaths.StoredPath(refused))?.LastError == nameof(TextKey.FailNameForbidden), "The refused name has no notice " + when);
        }
        await world.Start(); await world.Settle();
        if (folder) Directory.CreateDirectory(world.At(refused));
        File.WriteAllText(world.At(item), item);
        await world.Settle(); // Recorded, so what follows is its next change.
        File.AppendAllText(world.At(item), item);
        await OthersGoOn("while it runs");
        await world.Stop(); await world.Open(); await world.Start();
        await OthersGoOn("after a restart");
        var repaired = (await world.Call("pair.repair", new RepairPair(id))).GetProperty("detail").GetString()!;
        Check.Require(repaired.Contains("local=1") && repaired.Contains("remote=1"), "The Repair did not read both sides: " + repaired);
        await OthersGoOn("after a Repair");
    }

    // A synced item gets a name with a backslash: it was renamed, not deleted, also after its next change and after the walk of a restart.
    internal static async Task RenamedToRefused(TestHost world, string refused, bool folder)
    {
        const string id = "pair", synced = "a";
        await world.Open(); await world.Add(id);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Ignores = IgnoreRule.Defaults }, ct));
        string Item(string name) => folder ? name + "/item" : name;
        async Task<RemoteFacts?> InDropbox() => (await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, Item(synced)), default)).Facts;
        if (folder) Directory.CreateDirectory(world.At(synced));
        File.WriteAllText(world.At(Item(synced)), synced);
        await world.Start(); await world.Settle();
        var original = await InDropbox();
        Check.Require(original != null, "The fixture was not synced");
        async Task Kept(string when)
        {
            await world.Settle();
            Check.Require(await InDropbox() == original, "A renamed item counted as deleted " + when);
            Check.Require(world.Store.Pairs.Find(id, PathNames.Key(RelativePaths.StoredPath(Item(refused))))?.Local != null, "The item was forgotten under its new name " + when);
            Check.Require(world.Store.Pairs.VisibleNotice(id, synced)?.LastError == SavedNotice.Of(nameof(TextKey.FailNameForbidden), RelativePaths.StoredPath(refused)), "The renamed item has no notice " + when);
        }
        if (folder) Directory.Move(world.At(synced), world.At(refused)); else File.Move(world.At(synced), world.At(refused));
        await Kept("at the rename");
        File.AppendAllText(world.At(Item(refused)), refused);
        await Kept("after its next change");
        await world.Stop(); await world.Open(); await world.Start();
        await Kept("after a restart");
    }

    // A synced folder is renamed and another folder or a file takes its old name, reported in either order. At every listing the store already says
    // where the folder went and nothing it held is due as deleted, also when the new place is refused first and read later.
    internal static async Task OldNameTaken(TestHost world, bool folder, bool newFirst, bool refused)
    {
        const string id = "pair", old = "old", moved = "moved";
        string[] items = ["/first", "/inner/second"];
        await world.Open(); await world.Add(id);
        async Task<string?[]> Ids(string name) => await Task.WhenAll(items.Select(async item =>
            (await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name + item), default)).Facts?.Id));
        Directory.CreateDirectory(world.At(old + "/inner"));
        foreach (var item in items) File.WriteAllText(world.At(old + item), item);
        await world.Start(); await world.Settle();
        var original = await Ids(old);
        Check.Require(original.All(i => i != null), "The fixture was not synced");
        await world.Stop(); await world.Open(); // Not started: the check itself records.
        var pair = world.Definition(id);
        var store = world.Store.Observed;
        var number = world.Store.Pairs.Find(id, PathNames.Key(old))!.Local!.FileId;
        Directory.Move(world.At(old), world.At(moved));
        if (folder) Directory.CreateDirectory(world.At(old)); else File.WriteAllText(world.At(old), moved);
        void RequireHeld()
        {
            Check.Require(world.Store.Pairs.Find(id, PathNames.Key(moved))?.Local is { IsFolder: true, Size: < 0 } unread && unread.FileId == number, "The store did not say where the renamed folder went");
            var due = Task.Run(async () => { var keys = new List<string>(); await foreach (var row in store.DirtyKeysAsync(id, default)) keys.Add(row.Key); return keys; }).GetAwaiter().GetResult();
            Check.Require(!due.Any(key => items.Any(item => key == PathNames.Key(old + item))), "What the renamed folder held was due before its new place was read: " + string.Join(", ", due));
        }
        var open = !refused;
        var listings = 0;
        // One row in each write, so the store is looked at between the writes of a listing too.
        Task Record(params (string, bool)[] paths) => StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), Reports(paths), new(1, 1), world.Disk.Files, path => {
            if (path == moved) { listings++; RequireHeld(); return open; }
            if (path != old || !open || listings == 0) RequireHeld();
            return true;
        }, ct));
        await Record(newFirst ? [(old, true), (moved, true)] : [(moved, true), (old, true)]);
        Check.Require(listings == 1, "The renamed folder was not listed once");
        if (refused)
        {
            RequireHeld();
            open = true;
            await Record((moved, false));
        }
        Check.Require(world.Store.Pairs.Find(id, PathNames.Key(moved))?.Local is { Size: >= 0 }, "The renamed folder was not readable after its listing");
        await world.Start(); await world.Settle();
        Check.Require((await Ids(moved)).SequenceEqual(original) && (await Ids(old)).All(i => i == null), "The files did not keep their history in Dropbox");
        Check.Require((await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(pair.RemoteRoot, old), default)).Facts?.IsFolder == folder, "What took the old name was not synced");
    }

    // Nothing takes the old name: Dropbox gets the whole folder under the new one. New capitals alone never make the folder unread.
    internal static async Task OnlyRenamed(TestHost world, bool capitals)
    {
        const string id = "pair", old = "old", item = "/item";
        var renamed = capitals ? "OLD" : "moved";
        await world.Open(); await world.Add(id);
        async Task<RemoteFacts?> InDropbox(string path) => (await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, path), default)).Facts;
        Directory.CreateDirectory(Path.Combine(world.Parent, old));
        File.WriteAllText(Path.Combine(world.Parent, old + item), item);
        await world.Start(); await world.Settle();
        RemoteFacts? folder = await InDropbox(old), file = await InDropbox(old + item);
        await world.Stop(); await world.Open(); // Not started: the check itself records.
        var pair = world.Definition(id);
        world.Disk.Files.Move(pair, old, renamed, world.Disk.Files.Read(pair, old), caseOnly: capitals);
        (string, bool)[] paths = capitals ? [(renamed, true)] : [(old, false), (renamed, true)];
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(world.Store.Observed, 1, pair, new(pair, DriveType.Fixed), Reports(paths), new(1, 1), world.Disk.Files, path => {
            Check.Require(world.Store.Pairs.Find(id, PathNames.Key(path))?.Local is { } facts && facts.Size < 0 != capitals, "The renamed folder was stored in the wrong state before its listing");
            return true;
        }, ct));
        await world.Start(); await world.Settle();
        Check.Require(folder?.Id != null && (await InDropbox(renamed))?.Id == folder.Id && (await InDropbox(renamed + item))?.Id == file?.Id && file != null, "The folder was not renamed as a whole in Dropbox");
        Check.Require(capitals || await InDropbox(old) == null, "The old name is still in Dropbox");
    }

    // A folder with a left-out item in it, which only the phone has, is renamed on one side. The other side renames the same folder, the item and its exclusion
    // go along, nothing is left at the old name, and the item is never sent.
    internal static async Task RenamedWithLeftOut(TestHost world, bool onPhone)
    {
        const string id = "pair", old = "R", renamed = "T", file = "/file", leftOut = "/left out";
        string[] items = ["", file, leftOut];
        await world.Open(); await world.Add(id);
        long?[] Numbers(string name) => [.. items.Select(item => world.Seen(name + item).Facts?.FileId)];
        Directory.CreateDirectory(world.At(old));
        foreach (var item in new[] { file, leftOut }) File.WriteAllText(world.At(old + item), item);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Exclusions = [new(old + leftOut)] }, ct));
        await world.Start(); await world.Settle();
        var before = InDropbox(world, id); var numbers = Numbers(old);
        Check.Require(before.Count == 2 && before.ContainsKey(old) && before.ContainsKey(old + file) && numbers.All(n => n != null), "The fixture was not synced: " + string.Join(", ", before.Keys));
        if (onPhone) Directory.Move(world.At(old), world.At(renamed));
        else
        {
            var root = world.Definition(id).RemoteRoot;
            world.Accounts[id].User.Move(PathNames.RootedDropboxPath(root, old), PathNames.RootedDropboxPath(root, renamed));
        }
        await world.Settle();
        var after = InDropbox(world, id);
        Check.Require(after.Count == 2 && after.GetValueOrDefault(renamed) == before[old] && after.GetValueOrDefault(renamed + file) == before[old + file], "Dropbox does not have the same folder under the new name alone: " + string.Join(", ", after.Keys));
        Check.Require(!Path.Exists(world.At(old)) && Numbers(renamed).SequenceEqual(numbers), "The phone does not have the same folder under the new name alone");
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).SequenceEqual([renamed + leftOut]), "The exclusion did not go along");
        Check.Require(items.All(item => world.Store.Pairs.Find(id, PathNames.Key(old + item)) == null), "The old name is still stored");
        Check.Require(!EverSent(world, id, old + leftOut) && !EverSent(world, id, renamed + leftOut), "The left-out item was sent");
    }

    // A recorded file with such a name is still there after one report of it. An unread folder with such a name keeps what it held and what moves
    // into it, and only its real absence ends it.
    internal static async Task RefusedNameUnread(TestHost world)
    {
        const string id = "pair", refused = @"a\b", recorded = @"c\d", file = "file";
        await world.Open(); await world.Add(id);
        var pair = world.Definition(id);
        var store = world.Store.Observed;
        var stored = RelativePaths.StoredPath(refused);
        LocalFacts? Known(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        Task Record(string path) => StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, SettingsParser.Load().StoreBatchRows, pair, new(pair, DriveType.Fixed), Reports([(path, false)]), new(1, 1), world.Disk.Files, _ => false, ct));
        Directory.CreateDirectory(world.At(refused));
        foreach (var name in new[] { file, recorded }) File.WriteAllText(world.At(name), name);
        await StageLimit.Run("the store takes the phone's rows", ct => store.ApplyLocalAsync(id, [new(refused, LocalFacts.Unread(true, listedId: LocalInventory.Read(world.At(refused))!.FileId)), world.Seen(file), world.Seen(recorded)], null, ct));

        await Record(recorded);
        Check.Require(Known(RelativePaths.StoredPath(recorded)) == world.Seen(recorded).Facts, "One report of a recorded file with such a name forgot it");
        await Record(refused);
        Check.Require(Known(stored) is { IsFolder: true, Size: < 0 }, "The folder counted as read without a listing");
        File.Move(world.At(file), world.At(refused + "/" + file));
        await Record(file);
        Check.Require(Known(file) is { Size: < 0 }, "What moved into the unread folder counted as deleted");
        Check.Require(Known(stored) is { IsFolder: true, Size: < 0 }, "A folder that is there was taken for gone");
        Directory.Move(world.At(refused), Path.Combine(world.Disk.Root, "outside"));
        await Record(refused);
        Check.Require(Known(stored) == null, "A folder that is gone was not found gone");
    }

    internal enum Before { LeftOutNeverSynced, LeftOutSynced, Synced }

    // A known item goes into a folder that arrives: what was there before, where the item goes, the change, the names each round reports, where the
    // item was, and what must be readable there or beside it once the exclusion has gone along.
    internal static readonly (string Name, string[] Known, string Target, Action<Func<string, string>, Action<string>> Change, (string Path, bool Arrival)[][] Rounds, string Old, string[] Arrives)[] IntoArrived =
    [
        ("new folder", [], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); }, [[("A", false), ("N", true)]], "A", []),
        ("nested", [], "N/M/A", (at, move) => { Directory.CreateDirectory(at("N/M")); move("N/M/A"); }, [[("A", false), ("N", true)]], "A", []),
        ("made again", ["N/old"], "N/A", (at, move) => { Directory.Move(at("N"), at("../outside")); Directory.CreateDirectory(at("N")); move("N/A"); }, [[("A", false), ("N", true)]], "A", []),
        ("old name taken by a folder", [], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); Directory.CreateDirectory(at("A")); }, [[("A", true), ("N", true)]], "A", []),
        ("old name taken by a file", [], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); File.WriteAllText(at("A"), "taken"); }, [[("A", false), ("N", true)]], "A", []),
        ("departure reported later", [], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); }, [[("N", true)], [("A", false)]], "A", []),
        ("old name taken, reported later", [], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); Directory.CreateDirectory(at("A")); }, [[("N", true)], [("A", true)]], "A", []),
        ("known folder renamed to the old name", ["B/kept"], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); Directory.Move(at("B"), at("A")); }, [[("B", false), ("A", true), ("N", true)]], "A", []),
        ("into a renamed folder", ["R/kept"], "S/A", (at, move) => { Directory.Move(at("R"), at("S")); move("S/A"); }, [[("R", false), ("A", false), ("S", true)]], "A", []),
        ("old name taken by a full folder", [], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); Directory.CreateDirectory(at("A/inner")); File.WriteAllText(at("A/inner/kept"), "kept"); },
            [[("A", true), ("N", true)]], "A", ["A", "A/inner", "A/inner/kept"]),
        ("full folder, reported later", [], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); Directory.CreateDirectory(at("A")); File.WriteAllText(at("A/kept"), "kept"); },
            [[("N", true)], [("A", true)]], "A", ["A", "A/kept"]),
        ("known full folder renamed to the old name", ["B/kept"], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); Directory.Move(at("B"), at("A")); },
            [[("B", false), ("A", true), ("N", true)]], "A", ["A", "A/kept"]),
        ("known file renamed to the old name", ["B"], "N/A", (at, move) => { Directory.CreateDirectory(at("N")); move("N/A"); File.Move(at("B"), at("A")); },
            [[("B", false), ("A", false), ("N", true)]], "A", ["A"]),
        ("out of one renamed folder into another", ["R/kept", "Q/kept"], "S/A", (at, move) => { move("Q/A"); Directory.Move(at("Q"), at("S")); Directory.Move(at("R"), at("T")); },
            [[("R", false), ("T", true), ("Q", false), ("S", true)]], "R/A", ["T/kept", "S/kept"]),
        ("out of a replaced folder into a renamed one", ["R/kept", "Q/kept"], "S/A", (at, move) => { move("Q/A"); Directory.Move(at("Q"), at("S")); Directory.Move(at("R"), at("../outside")); Directory.CreateDirectory(at("R")); File.WriteAllText(at("R/other"), "other"); },
            [[("R", true), ("Q", false), ("S", true)]], "R/A", ["R/other", "S/kept"]),
        ("old name taken by a known file, into a known folder", ["N/kept", "B"], "N/A", (at, move) => { move("N/A"); File.Move(at("B"), at("A")); },
            [[("N/A", true), ("A", false), ("B", false)]], "A", ["A"]),
        ("old name taken by a known file, into a known folder, beside a new one", ["N/kept", "B"], "N/A", (at, move) => { move("N/A"); File.Move(at("B"), at("A")); Directory.CreateDirectory(at("Z")); },
            [[("N/A", true), ("A", false), ("B", false), ("Z", true)]], "A", ["A", "Z"]),
        (IntoReplaced, ["R/kept"], "R/x", (at, move) => { Directory.Move(at("R"), at("T")); Directory.CreateDirectory(at("R")); move("R/x"); Directory.CreateDirectory(at("A")); File.WriteAllText(at("A/kept"), "kept"); },
            [[("R", true), ("T", true), ("A", true)]], "A", ["A", "A/kept", "T/kept"]),
    ];
    private const string IntoReplaced = "into what replaced a renamed folder";

    // Around every write of the recorder the store is asked what a turn could do then: a left-out item is never readable before its exclusion is
    // there, and the old name of a synced one never counts as deleted before the new one is known.
    internal static async Task MovedIntoArrived(TestHost world, int row, bool folder, Before before, bool reversed)
    {
        const string id = "pair";
        var (_, known, target, change, rounds, old, arrives) = IntoArrived[row];
        string[] items = folder ? ["/first", "/second"] : [""];
        await world.Open(); await world.Add(id);
        ItemRow? Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(path));
        async Task<string?[]> Ids(string name) => await Task.WhenAll(items.Select(async item =>
            (await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name + item), default)).Facts?.Id));
        foreach (var file in known.Concat(items.Select(item => old + item)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(world.At(file))!);
            File.WriteAllText(world.At(file), file);
        }
        string?[] original = [];
        if (before != Before.LeftOutNeverSynced)
        {
            await world.Start(); await world.Settle();
            original = await Ids(old);
            Check.Require(original.All(i => i != null), "The fixture was not synced");
            await world.Stop(); await world.Open(); // Not started: the check itself records.
        }
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [], Exclusions = before == Before.Synced ? [] : [new(old)] }, ct));
        var pair = world.Definition(id);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [world.Seen(old), .. known.SelectMany(file => new[] { world.Seen(PathNames.Folder(file).TrimEnd('/')), world.Seen(file) })], null, ct));
        var number = Row(old)!.Local!.FileId;
        change(world.At, path => { if (folder) Directory.Move(world.At(old), world.At(path)); else File.Move(world.At(old), world.At(path)); });

        bool Excluded() => world.Definition(id).Rules.Exclusions.Any(e => e.Path == target);
        async Task Between()
        {
            var readable = Row(target)?.Local is { Size: >= 0 };
            Check.Require(!readable || Row(old)?.Local?.FileId != number, "The item was readable at its new place while the store still had it at the old one");
            Check.Require(!readable || before == Before.Synced || Excluded(), "The item was readable at its new place before its exclusion");
            await foreach (var due in world.Store.Observed.DirtyKeysAsync(id, default))
            {
                var item = Row(due.Key);
                Check.Require(before == Before.Synced || item?.Local is not { Size: >= 0 } || !PathNames.IsSelfOrUnderKey(due.Key, PathNames.Key(target)), "A left-out item was due: " + due.Key);
                Check.Require(readable || item is not { Local: null, Base: not null } || !PathNames.IsSelfOrUnderKey(due.Key, PathNames.Key(old)), "The old name counted as deleted before the new one was known: " + due.Key);
            }
        }
        var store = new WatchedStore(world.Store.Observed, Between);
        foreach (var round in rounds)
            await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, 1, pair, new(world.Definition(id), DriveType.Fixed), Reports(reversed ? [.. Enumerable.Reverse(round)] : round), new(1, 1), world.Disk.Files, _ => true, ct));
        await Between();
        Check.Require(Row(target)?.Local is { Size: >= 0 } now && now.FileId == number, "The item was not read at its new place");
        // While Dropbox still has a copy at the old place, that place stays left out too.
        if (before != Before.LeftOutSynced) Check.Require(arrives.All(path => Row(path)?.Local is { Size: >= 0 }), "What stands beside the moved item or at its old place was not read");
        if (before != Before.Synced) { Check.Require(Excluded(), "The exclusion did not follow the item"); return; }
        await world.Start(); await world.Settle();
        foreach (var path in arrives)
            Check.Require((await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(pair.RemoteRoot, path), default)).Facts != null, "Not in Dropbox: " + path);
        // A file whose old name was taken is a new file at its new name, as after a move between folders that were there before. Which number an item
        // keeps in what replaced a renamed folder depends on the order of the planner's steps, which has checks of its own.
        var sent = await Ids(target);
        Check.Require(sent.All(i => i != null), "The item is not in Dropbox at its new place");
        Check.Require(sent.SequenceEqual(original) || !folder && Path.Exists(world.At(old)) || IntoArrived[row].Name == IntoReplaced, "A synced item lost its history in Dropbox");
    }

    // The service runs, and a whole turn runs before and after every write and merge of the round that has the move: nothing of the left-out item is ever
    // sent, and a new folder that took its place arrives in the same session. A new file there is not sent: until an exclusion follows its item by ID, the old name
    // stays left out too, as an editor that saves a file also leaves a backup and a new file. A synced folder is replaced in the same round, and its new name sorts
    // before its old one: the file in it is moved in Dropbox. Were the new place stored before the old name, the turn between the two would send that file as a new one.
    internal static async Task ReplacedWhileRunning(TestHost world, bool folder)
    {
        const string id = "pair", old = "A", target = "N/A", kept = "/kept", synced = "T", movedTo = "C", file = "/file";
        string? number = null;
        void NothingSentAnew()
        {
            Check.Require(!EverSent(world, id, target) && (folder || !EverSent(world, id, old)), "The left-out item was sent, or the file at its old name");
            Check.Require(InDropbox(world, id).GetValueOrDefault(movedTo + file) is not { } now || now == number, "The synced file was sent as a new one");
        }
        var round = new WatchedRound(world, id, NothingSentAnew);
        WatchedStore? watched = null;
        await world.Open(_ => new ChangeObserver(watched = new(world.Store.Observed, round.Look, recorded: round.Recorded), SettingsParser.Load(), world.Disk.Files));
        await world.Add(id);
        void Fill(string path)
        {
            if (folder) Directory.CreateDirectory(path);
            File.WriteAllText(folder ? path + kept : path, path);
        }
        async Task Arrives(string path) => await Until(path + " sent", () => InDropbox(world, id).ContainsKey(path));
        string replacement = Path.Combine(world.Disk.Root, "replacement"), syncedReplacement = Path.Combine(world.Disk.Root, "synced replacement");
        Fill(world.At(old));
        Fill(replacement);
        if (folder)
        {
            Directory.CreateDirectory(world.At(synced));
            File.WriteAllText(world.At(synced + file), synced);
            Fill(syncedReplacement);
        }
        File.WriteAllText(world.At("first"), old);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Exclusions = [new(old)] }, ct));
        await world.Start();
        await Arrives("first");
        Check.Require(!EverSent(world, id, old), "The fixture's item was not left out");
        if (folder)
        {
            await Until("the synced folder is recorded", () => new[] { synced, synced + file }.All(path => world.Store.Pairs.Find(id, PathNames.Key(path))?.Base != null));
            number = InDropbox(world, id)[synced + file];
        }
        var walks = world.RepairCount(LogLine.InProgressOutcome);
        await round.Run(() =>
        {
            Directory.CreateDirectory(world.At("N"));
            if (folder)
            {
                Directory.Move(world.At(old), world.At(target)); Directory.Move(replacement, world.At(old));
                Directory.Move(world.At(synced), world.At(movedTo)); Directory.Move(syncedReplacement, world.At(synced));
            }
            else { File.Move(world.At(old), world.At(target)); File.Move(replacement, world.At(old)); }
        });
        Check.Require(!folder || watched!.Merges > 1, "No turn ran around the merges of both folders");
        if (folder)
        {
            await Arrives(old + kept);
            await Arrives(synced + kept);
            await Until("the synced file is moved", () => InDropbox(world, id) is var now && now.ContainsKey(movedTo + file) && !now.ContainsKey(synced + file));
        }
        await Until("the exclusion follows", () => world.Definition(id).Rules.Exclusions.Any(e => e.Path == target));
        File.WriteAllText(world.At("last"), old);
        await Arrives("last");
        NothingSentAnew();
        Check.Require(folder || world.Definition(id).Rules.Exclusions.Any(e => e.Path == old), "The old name of the file is no longer left out");
        Check.Require(round.Turns != 0 && !EverSent(world, id, target), "No turn ran between the writes, or the left-out item was sent");
        Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "The change walked the pair");
    }

    // While the app is closed a left-out folder is renamed and a new folder takes its name. The scan of the next start goes by the rules from before the rename. The new
    // folder is still read in that start, and nothing that only the old one held stays recorded in it. While Dropbox has the old one, both names stay left out.
    internal static async Task ReplacedWhileClosed(TestHost world, bool inDropbox)
    {
        const string id = "pair", old = "A", target = "C", hidden = "/hidden", kept = "/kept";
        await world.Open(); await world.Add(id);
        ItemRow? Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(path));
        async Task Arrives(string path) => await Until(path + " sent", () => InDropbox(world, id).ContainsKey(path));
        Directory.CreateDirectory(world.At(old));
        File.WriteAllText(world.At(old + hidden), old);
        // The phone knew the folder and its file before the folder was left out.
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [.. new[] { old, old + hidden }.Select(path => new LocalSeen(path, LocalInventory.Read(world.At(path))))], null, ct));
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Exclusions = [new(old)] }, ct));
        if (inDropbox) world.Accounts[id].User.CreateFolder(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, old));
        File.WriteAllText(world.At("first"), old);
        await world.Start();
        await Arrives("first");
        await Until("the fixture is read", () => Row(old) is { Local.Size: >= 0 } row && row.Remote != null == inDropbox);
        await world.Stop();
        Directory.Move(world.At(old), world.At(target));
        Directory.CreateDirectory(world.At(old));
        File.WriteAllText(world.At(old + kept), old);
        await world.Open();
        var walks = world.RepairCount(LogLine.InProgressOutcome);
        await world.Start();
        await Until("the exclusion follows", () => world.Definition(id).Rules.Exclusions.Any(e => e.Path == target));
        if (!inDropbox) await Arrives(old + kept);
        File.WriteAllText(world.At("last"), old);
        await Arrives("last");
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).Order(StringComparer.Ordinal).SequenceEqual(inDropbox ? [old, target] : [target]), "The exclusion did not follow the folder");
        Check.Require(!EverSent(world, id, target) && EverSent(world, id, old + kept) != inDropbox, "Something that is left out was sent");
        Check.Require(Row(old)?.Local is { IsFolder: true, Size: >= 0 } now && now.FileId == LocalInventory.Read(world.At(old))!.FileId, "The new folder stayed unread");
        Check.Require(inDropbox || Row(old + hidden)?.Local == null, "A file of the renamed folder stayed recorded in the new one");
        Check.Require(File.Exists(world.At(old + kept)) && File.Exists(world.At(target + hidden)), "Something was deleted on the phone");
        Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks + 1, "The start did not walk the pair once");
    }

    // A synced folder takes the old name of a left-out item while the rules that the loop gives stay the old ones: none of its files is deleted in Dropbox, and
    // each keeps its number there. A turn runs around every write and merge of the round.
    internal static async Task KnownFolderAtOldName(TestHost world, bool folder, bool synced)
    {
        const string id = "pair", old = "A", known = "B", target = "C", hidden = "/hidden";
        string[] files = ["/kept", "/inner/kept"];
        await world.Open(); await world.Add(id);
        Directory.CreateDirectory(world.At(known + "/inner"));
        foreach (var file in files) File.WriteAllText(world.At(known + file), file);
        void Make() { if (folder) Directory.CreateDirectory(world.At(old)); else File.WriteAllText(world.At(old), old); }
        if (synced) Make();
        await world.Start(); await world.Settle(); await world.Stop();
        var numbers = files.Select(file => InDropbox(world, id)[known + file]).ToArray();
        // Left out on the phone alone: Dropbox no longer has it.
        if (synced) world.Accounts[id].User.Delete(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, old));
        Make();
        if (folder) File.WriteAllText(world.At(old + hidden), old);
        void NothingLost()
        {
            var now = InDropbox(world, id);
            Check.Require(numbers.All(now.ContainsValue), "A file of the known folder was deleted in Dropbox: " + string.Join(", ", now.Keys));
            Check.Require(!EverSent(world, id, target), "The left-out item was sent");
        }
        var round = new WatchedRound(world, id, NothingLost);
        await world.Open(_ => new OldRules(new ChangeObserver(new WatchedStore(world.Store.Observed, round.Look, recorded: round.Recorded), SettingsParser.Load(), world.Disk.Files)));
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Exclusions = [new(old)] }, ct));
        await world.Start();
        File.WriteAllText(world.At("first"), old);
        await Until("the fixture is read", () => InDropbox(world, id).ContainsKey("first") && world.Store.Pairs.Find(id, PathNames.Key(old)) is { Local: not null, Remote: null });
        await round.Run(() =>
        {
            if (folder) Directory.Move(world.At(old), world.At(target)); else File.Move(world.At(old), world.At(target));
            Directory.Move(world.At(known), world.At(old));
        });
        await Until("the known folder is moved in Dropbox", () => {
            NothingLost();
            var now = InDropbox(world, id);
            return files.Zip(numbers).All(f => now.GetValueOrDefault(old + f.First) == f.Second) && !now.Keys.Any(path => PathNames.IsSelfOrUnderKey(PathNames.Key(path), PathNames.Key(known)));
        });
        File.WriteAllText(world.At("last"), old);
        await Until("last sent", () => InDropbox(world, id).ContainsKey("last"));
        NothingLost();
        Check.Require(round.Turns != 0 && world.Definition(id).Rules.Exclusions.Select(e => e.Path).SequenceEqual([target]), "No turn ran between the writes, or the exclusion did not follow the item");
        Check.Require(files.All(file => File.Exists(world.At(old + file))) && File.Exists(world.At(folder ? target + hidden : target)), "Something was deleted on the phone");
    }

    // What Dropbox has now: each path in the pair with its number.
    internal static Dictionary<string, string> InDropbox(TestHost world, string id)
    {
        var root = world.Definition(id).RemoteRoot;
        return world.Accounts[id].Snapshot(root).Entries.Select(e => (Path: PathNames.RelativeUnderDropboxRoot(root, e.Path), e.Facts!.Id)).Where(e => !string.IsNullOrEmpty(e.Path)).ToDictionary(e => e.Path!, e => e.Id);
    }

    // Dropbox names what it once had among the deleted items, so an item that was sent and taken away again is found too.
    private static bool EverSent(TestHost world, string id, string path)
    {
        var root = world.Definition(id).RemoteRoot;
        return world.Accounts[id].Snapshot(root, includeDeleted: true).Entries.Any(e => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), PathNames.Key(PathNames.RootedDropboxPath(root, path))));
    }

    /// <summary>One round of the running service that reads all of a change, with a whole turn before and after each of its writes and merges.</summary>
    private sealed class WatchedRound(TestHost world, string id, Action look)
    {
        private enum Stage { Idle, Before, Running, Ended }
        private volatile Stage stage;
        private readonly TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously), changed = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Turns { get; private set; }

        /// <summary>Makes the change while the recorder waits at the end of an earlier round, and returns when the round that reads it has ended.</summary>
        internal async Task Run(Action change)
        {
            stage = Stage.Before;
            try
            {
                File.WriteAllText(Path.Combine(world.Parent, "before"), id);
                await StageLimit.Run("the recorder waits", ct => held.Task.WaitAsync(ct));
                change();
            }
            finally { changed.SetResult(); }
            await StageLimit.Run("the round ends", ct => ended.Task.WaitAsync(ct));
        }

        /// <summary>The second file is made once the first is here, so another turn brings it: the turn that brought the first began and ended in this call.</summary>
        internal async Task Look()
        {
            if (stage != Stage.Running) return;
            try
            {
                Turns++;
                foreach (var name in new[] { "turn" + Turns, "after turn" + Turns })
                {
                    world.Accounts[id].User.Create(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name), [1]);
                    await Until(name, () => File.Exists(Path.Combine(world.Parent, name)));
                }
                look();
            }
            catch (Exception e) { ended.TrySetException(e); throw; }
        }

        internal async Task Recorded()
        {
            if (stage == Stage.Before) { held.SetResult(); await changed.Task; stage = Stage.Running; }
            else if (stage == Stage.Running) { stage = Stage.Ended; ended.TrySetResult(); }
        }
    }

    /// <summary>The observer under the rules that stood when it was attached. The loop gives it the saved ones for each round, so a round that begins with old
    /// rules is one in which they change after it began.</summary>
    private sealed class OldRules(ILocalObserver real) : PassedOn(real)
    {
        public override Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string, int?> repair, CancellationToken ct, Func<bool>? stillLinked = null, Action<string, long, bool>? reconcile = null)
        {
            var old = scope();
            return base.AttachAsync(pair, () => old, start, changed, repair, ct, stillLinked, reconcile);
        }
    }

    /// <summary>The observer that calls when the scan of a folder has its rules and has not yet stopped the next round.</summary>
    private sealed class ScanBegun(ILocalObserver real, Action begun) : PassedOn(real)
    {
        public override LocalSeen? ReadRangeRoot(PairDef pair, string path, bool owned, PathScope scope, Action<string, long, bool>? reconcile)
        {
            begun();
            return base.ReadRangeRoot(pair, path, owned, scope, reconcile);
        }
    }

    // A folder syncs again while a round is held that found something in another folder. The scan begins only once that round is stored, so it has the rules
    // from after it, also when the round moves an exclusion: a scan by the old rules would not look into the folder that took the old name. An observation
    // that ended instead shows as a loss and as a walk of the pair. With scanOpen the scan already has its rules when the round moves the exclusion. That one
    // does end the observation: the pair is walked once by the rules from after the round, and the folder is scanned again. When the round moves the exclusion,
    // the known folder is moved in Dropbox after the scan. A confirmed folder move restarts the session, and on Android every start walks the pair: one walk more.
    internal static async Task SyncsAgainDuringRound(TestHost world, bool ruleMoves, bool scanOpen = false)
    {
        const string id = "pair", again = "again", other = "other", known = "known", old = again + "/old", target = other + "/old", kept = "/kept", made = other + "/made";
        static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource waits = Signal(), changed = Signal(), held = Signal(), begun = Signal(), go = Signal();
        var started = false;
        var lost = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await world.Open(_ => {
            // The end of one round waits for the changes, so the next round reads all of them. That one waits before its first write.
            var store = new WatchedStore(world.Store.Observed, () => changed.Task.IsCompleted && held.TrySetResult() ? go.Task : Task.CompletedTask,
                recorded: () => Volatile.Read(ref started) && waits.TrySetResult() ? changed.Task : Task.CompletedTask);
            var observer = new ChangeObserver(store, SettingsParser.Load(), world.Disk.Files);
            observer.ObservationLost += (_, reason, _) => lost.Enqueue(reason);
            return new ScanBegun(observer, () => { begun.TrySetResult(); StageLimit.Run("the scan may go on", ct => go.Task.WaitAsync(ct)).GetAwaiter().GetResult(); });
        });
        void Change()
        {
            File.WriteAllText(world.At(made), made);
            if (!ruleMoves) return;
            Directory.Move(world.At(old), world.At(target));
            Directory.Move(world.At(known), world.At(old));
        }
        async Task SyncAgain()
        {
            await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [new(again, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, ct));
            world.Accounts[id].User.Create(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, "wake"), [1]);
        }
        await world.Add(id);
        foreach (var folder in new[] { old, other, known }) Directory.CreateDirectory(world.At(folder));
        foreach (var folder in new[] { again, other, known, old }) File.WriteAllText(world.At(folder + kept), folder);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Exclusions = [new(old)] }, ct));
        await world.Start();
        await Until("the fixture is synced", () => world.Definition(id).Rules.FirstSyncs.Count == 0 && InDropbox(world, id) is var now && new[] { again, other, known }.All(folder => now.ContainsKey(folder + kept)));
        var walks = world.RepairCount(LogLine.InProgressOutcome);
        try
        {
            if (scanOpen)
            {
                await SyncAgain();
                await StageLimit.Run("the scan has its rules", ct => begun.Task.WaitAsync(ct));
                Change();
                await Until("the round is stored", () => world.Definition(id).Rules.Exclusions.Any(e => e.Path == target) && world.Store.Pairs.Find(id, PathNames.Key(old + kept))?.Local != null);
            }
            else
            {
                Volatile.Write(ref started, true);
                File.WriteAllText(world.At("before"), id);
                await StageLimit.Run("the recorder waits", ct => waits.Task.WaitAsync(ct));
                Change();
                changed.SetResult();
                await StageLimit.Run("the round is held", ct => held.Task.WaitAsync(ct));
                await SyncAgain();
                // The turn that brings this file has read the rules too, and a turn begins its scans before it brings anything.
                await Until("a turn runs while the round is held", () => File.Exists(world.At("wake")));
                Check.Require(!begun.Task.IsCompleted, "The scan began before the round was stored");
            }
        }
        finally { changed.TrySetResult(); go.TrySetResult(); }
        await StageLimit.Run("the scan begins", ct => begun.Task.WaitAsync(ct));
        await Until("both folders are stored", () => world.Definition(id).Rules.FirstSyncs.Count == 0 && File.Exists(world.At("wake")) && InDropbox(world, id) is var now && now.ContainsKey(made) &&
            (!ruleMoves || now.ContainsKey(old + kept) && !now.ContainsKey(known + kept)));
        File.WriteAllText(world.At("last"), id);
        await Until("last sent", () => InDropbox(world, id).ContainsKey("last"));
        string[] expected = scanOpen ? [nameof(ChangeObserver.WalkAsync)] : [];
        Check.Require(lost.SequenceEqual(expected), "The observation was lost, or went on by old rules: " + string.Join(", ", lost));
        int walked = world.RepairCount(LogLine.InProgressOutcome) - walks, due = (scanOpen ? 3 : 1) + (ruleMoves ? 1 : 0);
        Check.Require(walked == due, $"Walks and scans that began: {walked}, expected {due}");
        Check.Require(InDropbox(world, id).ContainsKey(again + kept) && File.Exists(world.At(again + kept)) && (!ruleMoves || File.Exists(world.At(old + kept))), "A file was deleted");
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).SequenceEqual([ruleMoves ? target : old]) && !EverSent(world, id, target) && (ruleMoves || !EverSent(world, id, old)), "The left-out folder was sent");
    }

    // The scan of a folder that syncs again has read everything in it when a file there is changed, renamed, deleted and made. Each change is stored after the scan:
    // one that the scan covered would leave Dropbox with the old content or name, bring the deleted file back or miss the new one.
    internal static async Task ChangedDuringScan(TestHost world)
    {
        const string id = "pair", again = "again", kept = again + "/kept", edited = again + "/edited", renamed = again + "/renamed", moved = again + "/moved", deleted = again + "/deleted",
            made = again + "/made", content = "another content";
        bool scanning = false, changed = false;
        var lost = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await world.Open(_ => {
            var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
            observer.ObservationLost += (_, reason, _) => lost.Enqueue(reason);
            // The small folder is one batch, so all of it has been read when the first row is given.
            return new InterruptedWalk(observer, (_, _) => {
                if (!Volatile.Read(ref scanning) || changed) return Task.CompletedTask;
                File.WriteAllText(world.At(edited), content);
                File.Move(world.At(renamed), world.At(moved));
                File.WriteAllText(world.At(made), made); // Before the deletion, which frees a number that a new file could get.
                File.Delete(world.At(deleted));
                changed = true;
                return Task.CompletedTask;
            });
        });
        await world.Add(id);
        Directory.CreateDirectory(world.At(again));
        string[] files = [kept, edited, renamed, deleted];
        foreach (var file in files) File.WriteAllText(world.At(file), file);
        await world.Start();
        await Until("the fixture is synced", () => world.Definition(id).Rules.FirstSyncs.Count == 0 && InDropbox(world, id) is var now && files.All(now.ContainsKey));
        var numbers = InDropbox(world, id);
        var root = world.Definition(id).RemoteRoot;
        long? Size(string path) => world.Accounts[id].Snapshot(root).Entries.FirstOrDefault(e => e.Path == PathNames.RootedDropboxPath(root, path))?.Facts?.Size;
        var walks = world.RepairCount(LogLine.InProgressOutcome);
        Volatile.Write(ref scanning, true);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [new(again, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, ct));
        world.Accounts[id].User.Create(PathNames.RootedDropboxPath(root, "wake"), [1]); // The next turn reads the rules.
        await Until("every change is in Dropbox", () => world.Definition(id).Rules.FirstSyncs.Count == 0 && InDropbox(world, id) is var now && now.ContainsKey(made) && now.ContainsKey(moved) &&
            !now.ContainsKey(renamed) && !now.ContainsKey(deleted) && Size(edited) == content.Length);
        File.WriteAllText(world.At("last"), id);
        await Until("last sent", () => InDropbox(world, id).ContainsKey("last"));
        var after = InDropbox(world, id);
        Check.Require(changed && after.GetValueOrDefault(kept) == numbers[kept] && after.GetValueOrDefault(edited) == numbers[edited] && after.GetValueOrDefault(moved) == numbers[renamed] &&
            !after.ContainsKey(renamed) && !after.ContainsKey(deleted), "A file was deleted in Dropbox and sent again, or an old name came back: " + string.Join(", ", after.Keys));
        Check.Require(File.ReadAllText(world.At(kept)) == kept && File.ReadAllText(world.At(edited)) == content && File.ReadAllText(world.At(moved)) == renamed && File.ReadAllText(world.At(made)) == made &&
            !File.Exists(world.At(renamed)) && !File.Exists(world.At(deleted)), "A change on the phone was undone");
        Check.Require(lost.IsEmpty && world.RepairCount(LogLine.InProgressOutcome) == walks + 1, "The changes walked the pair: " + string.Join(", ", lost));
    }

    // Another folder has the name of a known one, and Dropbox has a new item in it. Once the folder is listed, that item is brought at the first moment at which
    // the store lets a turn bring it: it never counts as deleted afterwards.
    internal static async Task BroughtWhileListed(TestHost world, bool folder, bool synced, bool reversed)
    {
        const string id = "pair", place = "P", moved = "T", brought = "P/brought";
        await world.Open(); await world.Add(id);
        ItemRow? Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(path));
        Directory.CreateDirectory(world.At(place));
        File.WriteAllText(world.At(place + "/kept"), place);
        if (synced)
        {
            await world.Start(); await world.Settle();
            await world.Stop(); await world.Open(); // Not started: the check itself records.
        }
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [] }, ct));
        var pair = world.Definition(id);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [world.Seen(place), world.Seen(place + "/kept")], null, ct));
        Directory.Move(world.At(place), world.At(moved));
        Directory.CreateDirectory(world.At(place));
        File.WriteAllText(world.At(place + "/other"), moved);
        var remote = PathNames.RootedDropboxPath(pair.RemoteRoot, brought);
        if (folder) world.Accounts[id].User.CreateFolder(remote); else world.Accounts[id].User.Create(remote, [1]);
        await StageLimit.Run("the store takes Dropbox's rows", ct => world.Store.Observed.ApplyRemoteAsync(id, [.. world.Accounts[id].Snapshot(pair.RemoteRoot).Entries.Select(e => e with { Path = PathNames.RelativeUnderDropboxRoot(pair.RemoteRoot, e.Path)! })
            .Where(e => e.Path.Length != 0)], null, ct));
        var listed = false;
        async Task Turn()
        {
            var due = new List<string>();
            await foreach (var row in world.Store.Observed.DirtyKeysAsync(id, default)) due.Add(row.Key);
            if (!listed || !due.Contains(PathNames.Key(brought))) return;
            var item = Row(brought)!;
            Check.Require(item is { Local: null, Base: null }, "What was brought into the folder counted as deleted");
            if (folder) Directory.CreateDirectory(world.At(brought)); else File.WriteAllBytes(world.At(brought), [1]);
            await StageLimit.Run("the store takes the record", ct => world.Store.Base.RecordAsync(id, [new(item, RecordKind.Synced, LocalInventory.Read(world.At(brought)), item.Remote, null, null, 0)], ct));
        }
        var store = new WatchedStore(world.Store.Observed, Turn);
        (string, bool)[] round = [(place, true), (moved, true)];
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), Reports(reversed ? [.. Enumerable.Reverse(round)] : round), new(1, 1), world.Disk.Files, path => { listed |= path == place; return true; }, ct));
        await Turn();
        Check.Require(Path.Exists(world.At(brought)) && Row(brought) is { Local: { Size: >= 0 }, Base: not null }, "The new item was not brought, or was forgotten");
        Check.Require(Row(place + "/other")?.Local is { Size: >= 0 } && Row(moved + "/kept")?.Local is { Size: >= 0 } && Row(place + "/kept")?.Local == null, "The two folders were not read");
    }

    // The same with the running service: Dropbox gets a new file for the folder while that waits for its listing, the service itself brings it before the round
    // ends, and it keeps its number in Dropbox.
    internal static async Task BroughtWhileRunning(TestHost world)
    {
        const string id = "pair", place = "P", moved = "T", brought = "P/brought";
        string? number = null;
        var inRound = false;
        var round = new WatchedRound(world, id, () => {
            if (number == null && world.Store.Pairs.Find(id, PathNames.Key(place))?.Local is { Size: < 0 })
            {
                Check.Require(!File.Exists(world.At(brought)), "The fixture's file was there before");
                world.Accounts[id].User.Create(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, brought), [1]);
                number = InDropbox(world, id)[brought];
            }
            inRound |= File.Exists(world.At(brought));
        });
        await world.Open(_ => new ChangeObserver(new WatchedStore(world.Store.Observed, round.Look, recorded: round.Recorded), SettingsParser.Load(), world.Disk.Files));
        await world.Add(id);
        Directory.CreateDirectory(world.At(place));
        File.WriteAllText(world.At(place + "/kept"), place);
        await world.Start();
        await Until("the fixture is sent", () => InDropbox(world, id).ContainsKey(place + "/kept"));
        await round.Run(() =>
        {
            Directory.Move(world.At(place), world.At(moved));
            Directory.CreateDirectory(world.At(place));
            File.WriteAllText(world.At(place + "/other"), moved);
        });
        Check.Require(number != null && inRound, "The service did not bring the new file while the round ran");
        await Until("both folders are sent", () => InDropbox(world, id) is var now && now.ContainsKey(place + "/other") && now.ContainsKey(moved + "/kept") && !now.ContainsKey(place + "/kept"));
        File.WriteAllText(world.At("last"), place);
        await Until("last sent", () => InDropbox(world, id).ContainsKey("last"));
        Check.Require(File.ReadAllBytes(world.At(brought)).SequenceEqual(new byte[] { 1 }) && InDropbox(world, id).GetValueOrDefault(brought) == number, "The file that was brought counted as deleted");
    }

    // A left-out item is moved out of a renamed folder, back to its own path in the folder that was made there: the write of the moves names it with its number,
    // so its exclusion does not go along with the renamed folder, and nothing of it is ever sent.
    // The exclusion stays only with the shared store's rule for an item that stayed.
    internal static async Task StayedInReplaced(TestHost world, bool folder, bool reversed)
    {
        const string id = "pair", place = "R", moved = "T", item = "R/x", hidden = "/hidden", kept = "/kept";
        await world.Open(); await world.Add(id);
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        Directory.CreateDirectory(world.At(folder ? item : place));
        File.WriteAllText(world.At(folder ? item + hidden : item), item);
        File.WriteAllText(world.At(place + kept), place);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [], Exclusions = [new(item)] }, ct));
        var pair = world.Definition(id);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [world.Seen(place), world.Seen(place + kept), world.Seen(item)], null, ct));
        var number = Stored(item)!.FileId;
        Directory.Move(world.At(place), world.At(moved));
        Directory.CreateDirectory(world.At(place));
        if (folder) Directory.Move(world.At(moved + "/x"), world.At(item)); else File.Move(world.At(moved + "/x"), world.At(item));
        var replacement = world.Seen(place).Facts!.FileId;
        bool? named = null;
        var store = new WatchedStore(world.Store.Observed, () => {
            // The first state in which the store has the new folder is the one right after the write of the moves.
            if (Stored(place)?.FileId == replacement) named ??= Stored(item) is { Size: < 0 } unread && unread.FileId == number;
            return Task.CompletedTask;
        });
        (string, bool)[] round = [(place, true), (moved, true)];
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), Reports(reversed ? [.. Enumerable.Reverse(round)] : round), new(1, 1), world.Disk.Files, _ => true, ct));
        Check.Require(named == true, "The write of the moves did not name the item that stayed");
        Check.Require(Stored(item) is { Size: >= 0 } now && now.FileId == number, "The item that stayed was not read");
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).SequenceEqual([item]), "The exclusion left the item that stayed");
        await world.Start(); await world.Settle();
        Check.Require(InDropbox(world, id).ContainsKey(moved + kept) && !EverSent(world, id, item) && !EverSent(world, id, moved + "/x"), "The left-out item was sent, or the renamed folder was not");
    }

    // A left-out folder is renamed and another one is made at its old name; an item in it is left out by a rule of its own, and nothing of either was ever synced.
    // The item went back to its own path: its exclusion stays there, and only the folder's goes to the new name. Or it went along: both go, and until an exclusion
    // follows its item by ID, the old path stays left out too, so an unrelated item there is not sent. This notices a round that names only the two folders, which
    // takes the exclusion of the item that stayed along, and one that takes any item there for it, which leaves the item that went along without its own.
    internal static async Task StayedUnderLeftOut(TestHost world, bool folder, bool wentAlong)
    {
        const string id = "pair", place = "A", moved = "C", item = "A/own", along = "C/own", hidden = "/hidden", kept = "A/kept";
        await world.Open(); await world.Add(id);
        void Make(string text)
        {
            if (folder) Directory.CreateDirectory(world.At(item));
            File.WriteAllText(world.At(folder ? item + hidden : item), text);
        }
        Task Rules(params string[] paths) => StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [], Exclusions = [.. paths.Select(path => new Exclusion(path))] }, ct));
        void RequireRules(string when) => Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).SequenceEqual(wentAlong ? [moved, along, item] : [moved, item]),
            $"An exclusion is at the wrong name {when}: " + string.Join(", ", world.Definition(id).Rules.Exclusions.Select(e => e.Path)));
        Directory.CreateDirectory(world.At(place));
        Make(item);
        // The rule of the folder comes after the rows: under it the store takes none for the item.
        await Rules(item);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [world.Seen(place), world.Seen(item)], null, ct));
        await Rules(place, item);
        Directory.Move(world.At(place), world.At(moved));
        Directory.CreateDirectory(world.At(place));
        File.WriteAllText(world.At(kept), kept);
        if (wentAlong) Make(kept);
        else if (folder) Directory.Move(world.At(along), world.At(item));
        else File.Move(world.At(along), world.At(item));
        var pair = world.Definition(id);
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(world.Store.Observed, 1, pair, new(pair, DriveType.Fixed), Reports([(place, true), (moved, true)]), new(1, 1), world.Disk.Files, _ => true, ct));
        RequireRules("after the round");
        await world.Start(); await world.Settle();
        RequireRules("after the turn");
        Check.Require(InDropbox(world, id).ContainsKey(kept) && !EverSent(world, id, moved), "The left-out folder was sent, or the new one at its old name was not");
        Check.Require(!EverSent(world, id, item), "The item at the old path was sent");
    }

    // A known folder with files takes the old name of an item that is not left out: it is listed in the round that finds it there, once, also when only the folder
    // is reported that the item went into.
    internal static async Task FolderFoundAtOldName(TestHost world, bool folder, bool reported)
    {
        const string id = "pair", old = "A", known = "B", target = "N/A", kept = "/inner/kept";
        await world.Open(); await world.Add(id);
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        if (folder) Directory.CreateDirectory(world.At(old)); else File.WriteAllText(world.At(old), old);
        Directory.CreateDirectory(world.At(known + "/inner"));
        File.WriteAllText(world.At(known + kept), known);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [] }, ct));
        var pair = world.Definition(id);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [world.Seen(old), world.Seen(known), world.Seen(known + "/inner"), world.Seen(known + kept)], null, ct));
        LocalFacts item = Stored(old)!, taken = Stored(known)!;
        Directory.CreateDirectory(world.At("N"));
        if (folder) Directory.Move(world.At(old), world.At(target)); else File.Move(world.At(old), world.At(target));
        Directory.Move(world.At(known), world.At(old));
        var listed = new List<string>();
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(world.Store.Observed, 1, pair, new(pair, DriveType.Fixed), Reports(reported ? [(old, true), (known, false), ("N", true)] : [("N", true)]), new(1, 1), world.Disk.Files,
            path => { listed.Add(path); return true; }, ct));
        Check.Require(Stored(old) is { Size: >= 0 } now && now.FileId == taken.FileId && Stored(old + kept) is { Size: >= 0 }, "The folder at the old name was not read with its content");
        Check.Require(Stored(target) is { Size: >= 0 } there && there.FileId == item.FileId && Stored(known) == null && Stored(known + kept) == null, "The two items were not moved");
        Check.Require(listed.Count(path => path == old) == 1 && listed.Count(path => path == old + "/inner") == 1, "The folder at the old name was not listed exactly once: " + string.Join(", ", listed));
    }

    // A synced folder takes the old name of another item, whose change is reported without an arrival, and it cannot be watched there: it stays unread whatever
    // was seen of it before, and nothing it held counts as deleted. It is read once it can be watched.
    internal static async Task RefusedAtOldName(TestHost world, bool leftOut, bool reversed)
    {
        const string id = "pair", old = "A", known = "B", target = "C", kept = "/kept";
        await world.Open(); await world.Add(id);
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        File.WriteAllText(world.At(old), old);
        Directory.CreateDirectory(world.At(known));
        File.WriteAllText(world.At(known + kept), known);
        if (leftOut) await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Exclusions = [new(old)] }, ct));
        await world.Start(); await world.Settle();
        await world.Stop(); await world.Open(); // Not started: the check itself records.
        var pair = world.Definition(id);
        var number = Stored(known)!.FileId;
        Check.Require(InDropbox(world, id).ContainsKey(known + kept) && Stored(old) is { IsFolder: false, Size: >= 0 }, "The fixture was not synced");
        File.Move(world.At(old), world.At(target));
        Directory.Move(world.At(known), world.At(old));
        async Task NothingDeleted()
        {
            await foreach (var due in world.Store.Observed.DirtyKeysAsync(id, default))
                Check.Require(!PathNames.IsSelfOrUnderKey(due.Key, PathNames.Key(known)) || Stored(due.Key) != null || Stored(old + kept) is { Size: >= 0 }, "What the folder held counted as deleted: " + due.Key);
        }
        var store = new WatchedStore(world.Store.Observed, NothingDeleted);
        Task Record((string, bool)[] round, bool watched) => StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, 1, pair, new(world.Definition(id), DriveType.Fixed), Reports(round), new(1, 1), world.Disk.Files, _ => watched, ct));
        (string, bool)[] first = [(old, false), (known, false), (target, false)];
        await Record(reversed ? [.. Enumerable.Reverse(first)] : first, watched: false);
        await NothingDeleted();
        Check.Require(Stored(old) is { IsFolder: true, Size: < 0 } unread && unread.FileId == number, "The folder counted as read after a refused listing");
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).SequenceEqual(new[] { target }.Where(_ => leftOut)), "The exclusion did not follow the item");
        await Record([(old, false)], watched: true);
        Check.Require(Stored(old) is { Size: >= 0 } now && now.FileId == number && Stored(old + kept) is { Size: >= 0 }, "The folder was not read once it could be watched");
    }

    // A left-out item takes the old name of another one, and only the folder that the other one went into is reported: both exclusions follow in that round.
    internal static async Task LeftOutInTurn(TestHost world, bool folder)
    {
        const string id = "pair", first = "A", second = "B", target = "N/A";
        await world.Open(); await world.Add(id);
        void Move(string from, string to) { if (folder) Directory.Move(world.At(from), world.At(to)); else File.Move(world.At(from), world.At(to)); }
        foreach (var name in new[] { first, second })
            if (folder) Directory.CreateDirectory(world.At(name)); else File.WriteAllText(world.At(name), name);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [], Exclusions = [new(first), new(second)] }, ct));
        var pair = world.Definition(id);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [.. new[] { first, second }.Select(name => new LocalSeen(name, LocalInventory.Read(world.At(name))))], null, ct));
        Directory.CreateDirectory(world.At("N"));
        Move(first, target);
        Move(second, first);
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(world.Store.Observed, 1, pair, new(pair, DriveType.Fixed), Reports([("N", true)]), new(1, 1), world.Disk.Files, _ => true, ct));
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).Order(StringComparer.Ordinal).SequenceEqual([first, target]), "The exclusions did not follow both items");
        await foreach (var due in world.Store.Observed.DirtyKeysAsync(id, default))
            Check.Require(due.Key != PathNames.Key(first) && due.Key != PathNames.Key(target), "A left-out item was due: " + due.Key);
    }

    // A synced file goes out of a folder that is read again into the new folder at the old place of a left-out item, which is listed after the moves are written:
    // its old name never counts as deleted before the new one is known. One write has both names, before either folder is merged, whichever of them comes first.
    internal static async Task MovedIntoReplacement(TestHost world, string old)
    {
        const string id = "pair", again = "P", file = "P/file", moved = "N/moved";
        var target = old + "/file";
        await world.Open(); await world.Add(id);
        ItemRow? Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(path));
        Directory.CreateDirectory(world.At(again));
        File.WriteAllText(world.At(file), file);
        await world.Start(); await world.Settle();
        await world.Stop(); await world.Open(); // Not started: the check itself records.
        Directory.CreateDirectory(world.At(old));
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [], Exclusions = [new(old)] }, ct));
        var pair = world.Definition(id);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [world.Seen(old), new(again, LocalFacts.Unread(true, listedId: world.Seen(again).Facts!.FileId))], null, ct));
        Directory.CreateDirectory(world.At("N"));
        Directory.Move(world.At(old), world.At(moved));
        Directory.CreateDirectory(world.At(old));
        File.Move(world.At(file), world.At(target));
        var number = world.Seen(target).Facts!.FileId;
        var together = false;
        async Task Look()
        {
            together |= Row(file)?.Local == null && Row(target)?.Local is { Size: < 0 } unread && unread.FileId == number &&
                Row(old)?.Local is { Size: < 0 } && Row(again)?.Local is { Size: < 0 };
            await foreach (var due in world.Store.Observed.DirtyKeysAsync(id, default))
                Check.Require(due.Key != PathNames.Key(file) || Row(file)?.Local != null || Row(target)?.Local is { Size: >= 0 }, "The old name counted as deleted before the new one was known");
        }
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(new WatchedStore(world.Store.Observed, Look), 1, pair, new(pair, DriveType.Fixed), Reports([(again, false), (old, true), ("N", true)]), new(1, 1), world.Disk.Files, _ => true, ct));
        await Look();
        Check.Require(together, "The two names of the file were not written together before the folders were merged");
        Check.Require(Row(file)?.Local == null && Row(target)?.Local is { Size: >= 0 } && Row(again)?.Local is { Size: >= 0 }, "The file was not read at its new place");
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).SequenceEqual([moved]), "The exclusion did not follow the folder");
    }

    // The folder at the old place of a left-out item is read by the rules that hold after the move: another left-out folder that was moved into it and an ignored
    // name stay out, and the rest of it is read.
    internal static async Task LeftOutInReplacement(TestHost world, bool reversed)
    {
        const string id = "pair", first = "A", second = "C", inner = "A/C", hidden = "/file", kept = "A/kept", ignored = "A/desktop.ini";
        await world.Open(); await world.Add(id);
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        foreach (var name in new[] { first, second })
        {
            Directory.CreateDirectory(world.At(name));
            File.WriteAllText(world.At(name + hidden), name);
        }
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [], Exclusions = [new(first), new(second)], Ignores = IgnoreRule.Defaults }, ct));
        var pair = world.Definition(id);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [.. new[] { first, second }.Select(name => new LocalSeen(name, LocalInventory.Read(world.At(name))))], null, ct));
        Directory.CreateDirectory(world.At("N"));
        Directory.Move(world.At(first), world.At("N/A"));
        Directory.CreateDirectory(world.At(first));
        Directory.Move(world.At(second), world.At(inner));
        foreach (var file in new[] { kept, ignored }) File.WriteAllText(world.At(file), file);
        (string, bool)[] round = [(first, true), (second, false), ("N", true)];
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(world.Store.Observed, 1, pair, new(pair, DriveType.Fixed), Reports(reversed ? [.. Enumerable.Reverse(round)] : round), new(1, 1), world.Disk.Files, _ => true, ct));
        Check.Require(world.Definition(id).Rules.Exclusions.Select(e => e.Path).Order(StringComparer.Ordinal).SequenceEqual([inner, "N/A"]), "The exclusions did not follow both folders");
        Check.Require(Stored(first) is { Size: >= 0 } && Stored(kept) is { Size: >= 0 }, "The folder at the old place was not read");
        Check.Require(Stored(inner + hidden) == null && Stored("N/A" + hidden) == null && Stored(ignored) == null, "Something that is left out or ignored was read");
        await foreach (var due in world.Store.Observed.DirtyKeysAsync(id, default))
            Check.Require(!PathNames.IsSelfOrUnderKey(due.Key, PathNames.Key(inner)) && !PathNames.IsSelfOrUnderKey(due.Key, PathNames.Key("N/A")), "A left-out item was due: " + due.Key);
    }

    // Folders renamed in one round wait for each other's listings; what is in them is still asked for only once.
    internal static async Task RenamedTogether(TestHost world)
    {
        const string id = "pair", file = "/file";
        string[] names = ["first", "second", "third"];
        await world.Open(); await world.Add(id);
        var pair = world.Definition(id);
        foreach (var name in names)
        {
            Directory.CreateDirectory(Path.Combine(world.Parent, name));
            File.WriteAllText(Path.Combine(world.Parent, name + file), name);
        }
        var numbers = names.Select(name => world.Seen(name + file).Facts!.FileId).ToArray();
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [.. names.SelectMany(name => new[] { world.Seen(name), world.Seen(name + file) })], null, ct));
        foreach (var name in names) Directory.Move(Path.Combine(world.Parent, name), Path.Combine(world.Parent, "new " + name));
        var asked = new List<long>();
        var store = new WatchedStore(world.Store.Observed, () => Task.CompletedTask, asked.AddRange);
        await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), Reports([.. names.SelectMany(name => new[] { (name, false), ("new " + name, true) })]), new(1, 1), world.Disk.Files, _ => true, ct));
        Check.Require(numbers.All(number => asked.Count(a => a == number) == 1), "A file of a renamed folder was not read exactly once");
        Check.Require(names.All(name => world.Store.Pairs.Find(id, PathNames.Key("new " + name + file))?.Local is { Size: >= 0 } && world.Store.Pairs.Find(id, PathNames.Key(name + file))?.Local == null), "The folders were not renamed in the store");
    }

    // A new folder with many files is stored in parts while a moved item in it waits. A listing that ends in the middle ends no old name.
    internal static async Task NewFolderInParts(TestHost world, bool folder)
    {
        const string id = "pair", old = "A", target = "N/A", broken = "N/broken";
        const int files = 6, batch = 2;
        await world.Open(); await world.Add(id);
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        if (folder) Directory.CreateDirectory(world.At(old)); else File.WriteAllText(world.At(old), old);
        var number = LocalInventory.Read(world.At(old))!;
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [new(old, number)], null, ct));
        Directory.CreateDirectory(world.At(broken));
        foreach (var i in Enumerable.Range(0, files)) File.WriteAllText(world.At("N/" + i), old);
        if (folder) Directory.Move(world.At(old), world.At(target)); else File.Move(world.At(old), world.At(target));
        var pair = world.Definition(id);
        var parts = 0;
        var store = new WatchedStore(world.Store.Observed, () => {
            if (Enumerable.Range(0, files).Count(i => Stored("N/" + i) != null) is > 0 and < files)
            {
                parts++;
                Check.Require(Stored(target) == null && Stored(old) == number, "A moved item was stored with a part of the new folder");
            }
            return Task.CompletedTask;
        });
        Task Record(Func<string, bool> watch) => StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, batch, pair, new(pair, DriveType.Fixed), Reports([(old, false), ("N", true)]), new(1, 1), world.Disk.Files, watch, ct));
        var ended = false;
        try { await Record(path => path != broken ? true : throw new IOException(broken)); }
        catch (IOException e) when (e.Message == broken) { ended = true; }
        Check.Require(ended && Stored(old) == number && Stored(target) == null, "A listing that ended in the middle ended an old name");
        await Record(_ => true);
        Check.Require(parts != 0, "The new folder was not stored in parts");
        Check.Require(Stored(old) == null && Stored(target) == number, "The item was not moved once the listing was whole");
    }

    // The old place cannot be looked at: nothing there counts as deleted, and the exclusion still follows the folder to where it is read.
    internal static async Task MovedFromClosed(TestHost world)
    {
        const string id = "pair", closed = "closed", old = closed + "/A", target = "N/A";
        await world.Open(); await world.Add(id);
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        Directory.CreateDirectory(world.At(old));
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { Exclusions = [new(old)] }, ct));
        var pair = world.Definition(id);
        var number = LocalInventory.Read(world.At(old))!;
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(id, [new(closed, LocalInventory.Read(world.At(closed))), new(old, number)], null, ct));
        Directory.CreateDirectory(world.At("N"));
        Directory.Move(world.At(old), world.At(target));
        var rights = File.GetUnixFileMode(world.At(closed));
        try
        {
            File.SetUnixFileMode(world.At(closed), UnixFileMode.None);
            var store = new WatchedStore(world.Store.Observed, () => {
                Check.Require(Stored(target) is not { Size: >= 0 } || world.Definition(id).Rules.Exclusions.Any(e => e.Path == target), "The folder was readable before its exclusion");
                return Task.CompletedTask;
            });
            await StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), Reports([("N", true)]), new(1, 1), world.Disk.Files, _ => true, ct));
        }
        finally { File.SetUnixFileMode(world.At(closed), rights); }
        Check.Require(Stored(old) is { Size: < 0 } unread && unread.FileId == number.FileId, "A place that cannot be looked at counted as empty");
        Check.Require(Stored(target) == number && world.Definition(id).Rules.Exclusions.Any(e => e.Path == target), "The exclusion did not follow the folder");
    }

    /// <summary>The real store, with a look at it before and after each write and merge of the recorder, and a call after the write that ends a round.</summary>
    internal sealed class WatchedStore(IObservedStore real, Func<Task> look, Action<long[]>? asked = null, Func<Task>? recorded = null) : IObservedStore
    {
        private Task Look() => look();
        internal int Merges { get; private set; }
        public Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct) => ApplyLocalAsync(pairId, seen, cursor, null!, ct); // The real store answers with its own rules.
        public async Task<PathScope> ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, PathScope scope, CancellationToken ct)
        {
            await Look();
            var rules = await real.ApplyLocalAsync(pairId, seen, cursor, scope, ct);
            await Look();
            if (cursor != null && recorded != null) await recorded();
            return rules;
        }
        public async Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct) { await Look(); return new WatchedListing(this, await real.OpenRepairAsync(pairId, firstSync, rangeKey, ct)); }
        private sealed class WatchedListing(WatchedStore store, IRepairSession real) : IRepairSession
        {
            public PathScope Scope => real.Scope;
            public Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct) => real.AddLocalAsync(batch, ct);
            public Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct) => real.AddRemoteAsync(batch, ct);
            public Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct) => real.AddDeletedNamesAsync(keys, ct);
            public async Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct, JournalPosition? start = null)
            {
                await store.Look();
                var changed = await real.MergeAsync(localComplete, remoteComplete, ct, start);
                store.Merges++;
                await store.Look();
                return changed;
            }
            public ValueTask DisposeAsync() => real.DisposeAsync();
        }
        public Task<ILookup<long, string>> PathsByLocalIdAsync(string pairId, long[] fileIds, CancellationToken ct) { asked?.Invoke(fileIds); return real.PathsByLocalIdAsync(pairId, fileIds, ct); }
        public Task<IReadOnlyList<string>> UnreadFoldersAsync(string pairId, CancellationToken ct) => real.UnreadFoldersAsync(pairId, ct);
        public IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct, string after = "") => real.SubtreeAsync(pairId, key, ct, after);
        public Task<(string Entry, string Path)?> RecoveryAsync(string id, string hash, string after, CancellationToken ct) => real.RecoveryAsync(id, hash, after, ct);
        public Task ForgetLocalCursorAsync(string pairId, CancellationToken ct) => real.ForgetLocalCursorAsync(pairId, ct);
        public Task<bool?> PinnedAncestorAsync(string pairId, string key, CancellationToken ct) => real.PinnedAncestorAsync(pairId, key, ct);
        public IAsyncEnumerable<ItemRow> OnlineOnlyListAsync(string pairId, CancellationToken ct, string after = "") => real.OnlineOnlyListAsync(pairId, ct, after);
        public Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct) => real.ApplyRemoteAsync(pairId, seen, cursor, ct);
        public IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, CancellationToken ct) => real.DirtyKeysAsync(pairId, ct);
        public Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct) => real.LocalCursorAsync(pairId, ct);
        public Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct) => real.RemoteCursorAsync(pairId, ct);
        public Task<long?> NextDueAsync(string pairId, CancellationToken ct) => real.NextDueAsync(pairId, ct);
        public Task<IReadOnlySet<string>> MovedOutAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct) => real.MovedOutAsync(pairId, keys, ct);
        public Task<IReadOnlyDictionary<string, long>> MovedInDropboxAsync(string pairId, string key, CancellationToken ct) => real.MovedInDropboxAsync(pairId, key, ct);
        public Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct) => real.IsDeletedNameAsync(pairId, key, ct);
        public IAsyncEnumerable<ItemRow> RemovalTargetsAsync(string pairId, string key, CancellationToken ct) => real.RemovalTargetsAsync(pairId, key, ct);
    }

    // Replace the root after the watcher drained its input, before it commits the observed change.
    internal static async Task ReplacedRoot(Context context)
    {
        await using var world = new TestHost(context);
        await world.Open();
        await world.Add("pair");
        var pair = world.Definition("pair");
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var scope = new PathScope(pair, DriveType.Fixed);
        var start = observer.Head();
        using var deadline = new CancellationTokenSource(Check.HangLimit);
        await foreach (var _ in observer.WalkAsync(pair, scope, null, deadline.Token)) { }
        var lost = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaf = Path.Combine(pair.LocalRoot, "item");
        await observer.AttachAsync(pair, () => {
            if (File.Exists(leaf)) {
                Directory.Move(pair.LocalRoot, Path.Combine(world.Disk.Root, "previous"));
                Directory.CreateDirectory(pair.LocalRoot);
            }
            return scope;
        }, start, () => { }, (cause, _) => lost.TrySetResult(cause), deadline.Token);
        File.WriteAllText(leaf, "change");
        Check.Require(await lost.Task.WaitAsync(deadline.Token) == nameof(TextKey.FailRootChanged), "Watcher lost the root refusal");
    }

    // No pump runs before attach: the parent creation or rename stays queued until the dependent move.
    internal static async Task MoveIntoNewOrRenamedParent(Context context, bool renamed)
    {
        using var disk = new TestStorage(context);
        const string source = "old/sub", target = "new/sub";
        Directory.CreateDirectory(Path.Combine(disk.Root, source));
        if (renamed) Directory.CreateDirectory(Path.Combine(disk.Root, "before"));
        // The walk of one folder asks the store for the unread folders beside it.
        await using var store = await StageLimit.Run("the store opens", ct => Db.OpenAsync(Path.Combine(disk.State, "fixture.db"), disk.Files, ct));
        await using var observer = new ChangeObserver(store.Observed, SettingsParser.Load(), disk.Files);
        string? loss = null;
        var pair = await Walk(observer, disk, disk.Root, reason => loss = reason);
        if (renamed) disk.Files.Move(pair, "before", "new", disk.Files.Read(pair, "before"), caseOnly: false);
        else disk.Files.Folder(pair, "new", null);
        disk.Files.Move(pair, source, target, disk.Files.Read(pair, source), caseOnly: false);
        var moved = observer.Head();
        File.WriteAllText(Path.Combine(disk.Root, target, "child"), "observed");
        var changed = observer.Head();
        Check.Require(loss == null && changed.NextUsn > moved.NextUsn, loss ?? "moved subtree no longer observed");
        await StageLimit.Run("the store takes the pair", ct => store.Pairs.AddAsync(pair, ct));
        await BothWalkOrders(disk, pair, observer, store, changed, source, target);
        Check.Require(loss == null, loss ?? "reused name");
    }

    // Moving the watched root loses observation; replace its member inline, as a session restart can.
    internal static async Task RestartDuringHead(Context context)
    {
        using var disk = new TestStorage(context);
        var root = Directory.CreateDirectory(Path.Combine(disk.Root, "before")).FullName;
        var target = Path.Combine(disk.Root, "after");
        var pair = disk.Pair("pair", root, "", new([], []), "", "");
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, ct)) { } });
        bool restarted = false;
        observer.ObservationLost += (id, _, _) =>
        {
            observer.Detach(id);
            var replacement = disk.Pair(id, target, "", new([], []), "", "");
            observer.ReadRangeRoot(replacement, "missing", false, new(replacement, DriveType.Fixed), null);
            restarted = true;
        };
        Directory.Move(root, target);
        observer.Head();
        Check.Require(restarted, "root move did not restart observation during Head");
    }

    // A folder moved away and another created under its name, walked in either order.
    private static async Task BothWalkOrders(TestStorage disk, PairDef pair, ChangeObserver observer, Db store, JournalPosition start, string source, string target)
    {
        // Force both walk orders without a Head or pump to decode the rename for us. A walk that meets a watch under another name loses the observation.
        const string destination = "again";
        var scope = new PathScope(pair, DriveType.Fixed);
        foreach (var (from, to, order) in new[] {
            (target, source, new[] { source, target }),
            (source, destination, new[] { source, destination })
        })
        {
            Directory.Move(Path.Combine(disk.Root, from), Path.Combine(disk.Root, to));
            Directory.CreateDirectory(Path.Combine(disk.Root, from));
            foreach (var folder in order)
            {
                var selected = observer.ReadRangeRoot(pair, folder, false, scope, null);
                Check.Require(selected is { Facts.IsFolder: true }, folder);
                await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, scope, selected, ct)) { } });
            }
            foreach (var folder in order)
            {
                var before = observer.Head();
                var leaf = Path.Combine(disk.Root, folder, "child");
                File.WriteAllText(leaf, "observed");
                File.Delete(leaf);
                Check.Require(observer.Head().NextUsn > before.NextUsn, "No longer observed: " + folder);
            }
        }
        // A watch that kept an old name would record the change there, and nothing under the name the folder has now.
        string? lost = null;
        await StageLimit.Run("the observation is attached", ct => observer.AttachAsync(pair, () => scope, start, () => { }, (cause, _) => Volatile.Write(ref lost, cause), ct));
        foreach (var folder in new[] { source, target, destination })
        {
            var leaf = PathNames.Child(folder, "child");
            File.WriteAllText(Path.Combine(disk.Root, leaf), "observed");
            await Until(leaf + " recorded", () => Volatile.Read(ref lost) != null || store.Pairs.Find(pair.Id, PathNames.Key(leaf))?.Local != null);
            Check.Require(Volatile.Read(ref lost) == null, "Lost observation: " + lost);
        }
    }
}
