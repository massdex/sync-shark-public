using System.Buffers.Binary;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;

namespace SyncShark.Android.Tests;

/// <summary>Moves folders under the real observer on the emulator's shared storage, without a recovery walk.</summary>
internal static class ObserverMoveTests
{
    // Reports a loss from before the first walk on, so one during the walk counts too.
    private static async Task<PairDef> Walk(ChangeObserver observer, TestStorage disk, string root, Action<string> lost)
    {
        var pair = disk.Pair("pair", root, "", new([], []), "", "");
        observer.ObservationLost += (_, reason, _) => lost(reason);
        await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) { }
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
            var loss = queue.Decode(ref bytes, out var folder, out var name, out _, out _);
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

    // Copies of every record the kernel has queued: the queue's buffer is reused by the next read.
    private static List<byte[]> Records(InotifyQueue queue)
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
        const string id = "pair", leaf = "observed";
        await world.Add(id).WaitAsync(deadline.Token);
        var pair = world.Definition(id);
        await using ILocalObserver observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var scope = new PathScope(pair, DriveType.Fixed);
        var start = observer.Head();
        await foreach (var _ in observer.WalkAsync(pair, scope, null, deadline.Token)) { }
        var recorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var idle = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        var poll = LogLine.Of("Stage", "Poll", "", id + " watcher", "Idle");
        ((ITracedObserver)observer).SetTrace(pair, new(id, new PollLog(line => {
            if (line != poll) return;
            first.TrySetResult(Thread.CurrentThread);
            if (recorded.Task.IsCompletedSuccessfully) idle.TrySetResult(Thread.CurrentThread);
        }), SettingsParser.Load().StoreBatchRows));
        bool attached = false;
        await observer.AttachAsync(pair, () => scope, start, () => { if (Volatile.Read(ref attached)) recorded.TrySetResult(); },
            (_, _) => recorded.TrySetException(new IOException("Lost observation")), deadline.Token).WaitAsync(deadline.Token);
        var original = await first.Task.WaitAsync(deadline.Token);
        Volatile.Write(ref attached, true);
        var source = Path.Combine(world.Disk.Root, leaf);
        File.WriteAllText(source, leaf);
        File.Move(source, Path.Combine(pair.LocalRoot, leaf));
        await recorded.Task.WaitAsync(deadline.Token);
        Check.Require(world.Store.Pairs.Find(id, PathNames.Key(leaf))?.Local != null, leaf);
        // The poll has committed to the native wait: there is no token check after the trace.
        var reader = await idle.Task.WaitAsync(deadline.Token);
        Check.Require(!reader.IsThreadPoolThread, "Native poll borrowed a pool worker");
        Check.Require(reader == original, "Native poll changed threads between batches");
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
        string At(string path) => Path.Combine(world.Parent, path);
        ItemRow? Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(RelativePaths.StoredPath(path)));
        string? Notice() => world.Store.Pairs.VisibleNotice(id, RelativePaths.StoredPath(refused))?.LastError;
        async Task Sent(string name)
        {
            File.WriteAllText(At(name), name);
            await Until(name + " sent", () => world.Accounts[id].Snapshot(root).Entries.Any(e => e.Path == root + "/" + name));
        }
        await world.Start(); await world.Settle();
        if (folder) Directory.CreateDirectory(At(refused));
        File.WriteAllText(At(item), item);
        await Sent(ordinary);
        await Until("notice of the refused name", () => Notice() == nameof(TextKey.FailNameForbidden));
        File.AppendAllText(At(item), item);
        await Sent(later); // Recorded after the change before it.
        Check.Require(Row(item)?.Local != null && Row(refused)?.Local != null, "The next change of an item with a refused name forgot it");
        await Until("the notice stays", () => Notice() == nameof(TextKey.FailNameForbidden));
        Check.Require(world.Accounts[id].Snapshot(root).Entries.Length == 2, "Something with a refused name was sent");
        if (folder) Directory.Delete(At(refused), true); else File.Delete(At(refused));
        await Until("the deleted item and its notice are gone", () => Row(item) == null && Row(refused) == null && Notice() == null);
    }

    // A synced item gets a name with a backslash: it was renamed, not deleted, also after its next change and after the walk of a restart.
    internal static async Task RenamedToRefused(TestHost world, string refused, bool folder)
    {
        const string id = "pair", synced = "a";
        await world.Open(); await world.Add(id);
        string At(string path) => Path.Combine(world.Parent, path);
        string Item(string name) => folder ? name + "/item" : name;
        async Task<RemoteFacts?> InDropbox() => (await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, Item(synced)), default)).Facts;
        if (folder) Directory.CreateDirectory(At(synced));
        File.WriteAllText(At(Item(synced)), synced);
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
        if (folder) Directory.Move(At(synced), At(refused)); else File.Move(At(synced), At(refused));
        await Kept("at the rename");
        File.AppendAllText(At(Item(refused)), refused);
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
        string At(string path) => Path.Combine(world.Parent, path);
        async Task<string?[]> Ids(string name) => await Task.WhenAll(items.Select(async item =>
            (await world.Accounts[id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name + item), default)).Facts?.Id));
        Directory.CreateDirectory(At(old + "/inner"));
        foreach (var item in items) File.WriteAllText(At(old + item), item);
        await world.Start(); await world.Settle();
        var original = await Ids(old);
        Check.Require(original.All(i => i != null), "The fixture was not synced");
        await world.Stop(); await world.Open(); // Not started: the check itself records.
        var pair = world.Definition(id);
        var store = world.Store.Observed;
        var number = world.Store.Pairs.Find(id, PathNames.Key(old))!.Local!.FileId;
        Directory.Move(At(old), At(moved));
        if (folder) Directory.CreateDirectory(At(old)); else File.WriteAllText(At(old), moved);
        void RequireHeld()
        {
            Check.Require(world.Store.Pairs.Find(id, PathNames.Key(moved))?.Local is { IsFolder: true, Size: < 0 } unread && unread.FileId == number, "The store did not say where the renamed folder went");
            var due = Task.Run(async () => { var keys = new List<string>(); await foreach (var row in store.DirtyKeysAsync(id, default)) keys.Add(row.Key); return keys; }).GetAwaiter().GetResult();
            Check.Require(!due.Any(key => items.Any(item => key == PathNames.Key(old + item))), "What the renamed folder held was due before its new place was read: " + string.Join(", ", due));
        }
        var open = !refused;
        var listings = 0;
        // One row in each write, so the store is looked at between the writes of a listing too.
        Task Record(params (string, bool)[] paths) => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), paths, new(1, 1), world.Disk.Files, path => {
            if (path == moved) { listings++; RequireHeld(); return open; }
            if (path != old || !open || listings == 0) RequireHeld();
            return true;
        }, default);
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
        await ObservationRecorder.ApplyAsync(world.Store.Observed, 1, pair, new(pair, DriveType.Fixed), paths, new(1, 1), world.Disk.Files, path => {
            Check.Require(world.Store.Pairs.Find(id, PathNames.Key(path))?.Local is { } facts && facts.Size < 0 != capitals, "The renamed folder was stored in the wrong state before its listing");
            return true;
        }, default);
        await world.Start(); await world.Settle();
        Check.Require(folder?.Id != null && (await InDropbox(renamed))?.Id == folder.Id && (await InDropbox(renamed + item))?.Id == file?.Id && file != null, "The folder was not renamed as a whole in Dropbox");
        Check.Require(capitals || await InDropbox(old) == null, "The old name is still in Dropbox");
    }

    // An unread folder with such a name keeps what it held and what moves into it, and beside a folder without facts only its real absence counts.
    internal static async Task RefusedNameUnread(TestHost world)
    {
        const string id = "pair", refused = @"a\b", file = "file";
        await world.Open(); await world.Add(id);
        var pair = world.Definition(id);
        var store = world.Store.Observed;
        var stored = RelativePaths.StoredPath(refused);
        string At(string path) => Path.Combine(world.Parent, path);
        LocalFacts? Known(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))?.Local;
        Task Record(string path) => ObservationRecorder.ApplyAsync(store, SettingsParser.Load().StoreBatchRows, pair, new(pair, DriveType.Fixed), [(path, false)], new(1, 1), world.Disk.Files, _ => false, default);
        async Task<string[]> Unproven()
        {
            var paths = new List<string>();
            await foreach (var row in ObservationRecorder.UnprovenFolders(store, pair, "", default)) paths.Add(row.Path);
            return [.. paths];
        }
        Directory.CreateDirectory(At(refused));
        File.WriteAllText(At(file), file);
        await store.ApplyLocalAsync(id, [new(refused, LocalFacts.Unread(true, listedId: LocalInventory.Read(At(refused))!.FileId)), new(file, LocalInventory.Read(At(file)))], null, default);

        await Record(refused);
        Check.Require(Known(stored) is { IsFolder: true, Size: < 0 }, "The folder counted as read without a listing");
        File.Move(At(file), At(refused + "/" + file));
        await Record(file);
        Check.Require(Known(file) is { Size: < 0 }, "What moved into the unread folder counted as deleted");
        Check.Require((await Unproven()).Length == 0, "A folder that is there was taken for gone");
        Directory.Move(At(refused), Path.Combine(world.Disk.Root, "outside"));
        Check.Require((await Unproven()).SequenceEqual([stored]), "A folder that is gone was not found gone");
    }

    private static Task Until(string outcome, Func<bool> reached) => StageLimit.Run(outcome, async ct => {
        while (!reached()) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
    });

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
        await using var store = await Db.OpenAsync(Path.Combine(disk.State, "fixture.db"), disk.Files, default);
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
        Check.Require(await BothWalkOrders(disk, pair, observer, source, target) && loss == null, loss ?? "reused name");
    }

    // Moving the watched root loses observation; replace its member inline, as a session restart can.
    internal static async Task RestartDuringHead(Context context)
    {
        using var disk = new TestStorage(context);
        var root = Directory.CreateDirectory(Path.Combine(disk.Root, "before")).FullName;
        var target = Path.Combine(disk.Root, "after");
        var pair = disk.Pair("pair", root, "", new([], []), "", "");
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) { }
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
    private static async Task<bool> BothWalkOrders(TestStorage disk, PairDef pair, ChangeObserver observer, string source, string target)
    {
        // Force both walk orders without a Head or pump to decode the rename for us.
        const string destination = "again";
        var events = new List<string>();
        observer.SetTrace(pair, new(pair.Id, new PollLog(events.Add), SettingsParser.Load().StoreBatchRows));
        foreach (var (from, to, order) in new[] {
            (target, source, new[] { source, target }),
            (source, destination, new[] { source, destination })
        })
        {
            Directory.Move(Path.Combine(disk.Root, from), Path.Combine(disk.Root, to));
            Directory.CreateDirectory(Path.Combine(disk.Root, from));
            foreach (var folder in order)
            {
                var scope = new PathScope(pair, DriveType.Fixed);
                var selected = observer.ReadRangeRoot(pair, folder, false, scope, null);
                Check.Require(selected is { Facts.IsFolder: true }, folder);
                await foreach (var _ in observer.WalkAsync(pair, scope, selected, default)) { }
                Check.Require(events.Contains(LogLine.Of("Stage", "Observed", to, pair.Id + " watcher", "MovedTo")), to);
            }
            foreach (var folder in order)
            {
                events.Clear();
                var leaf = PathNames.Child(folder, "child");
                File.WriteAllText(Path.Combine(disk.Root, leaf), "observed");
                File.Delete(Path.Combine(disk.Root, leaf));
                observer.Head();
                Check.Require(events.Contains(LogLine.Of("Stage", "Observed", leaf, pair.Id + " watcher", "Delete")), leaf);
            }
        }
        return true;
    }
}
