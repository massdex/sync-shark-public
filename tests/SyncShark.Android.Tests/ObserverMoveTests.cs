using System.Buffers.Binary;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Tests;

/// <summary>Runs the real kernel queue on the emulator's shared storage, without a recovery walk.</summary>
internal static class ObserverMoveTests
{
    internal static void Run(Context context, bool outside)
    {
        using var disk = new TestStorage(context);
        var root = Directory.CreateDirectory(Path.Combine(disk.Root, "root")).FullName;
        const string source = "parent/before", child = "/child", target = "after";
        Directory.CreateDirectory(Path.Combine(root, source + child));
        using var queue = new InotifyQueue(root, SettingsParser.Load().JournalPageBufferBytes);
        foreach (var folder in new[] { "", "parent", source, source + child })
            Check.Require(queue.Watch(folder, out _), folder);
        Directory.Move(Path.Combine(root, source), Path.Combine(outside ? disk.Root : root, target));
        var events = new List<(uint Mask, uint Cookie, string Path, bool Arrival)>();
        var loss = Drain(queue, events);
        if (outside) { Check.Require(loss != null, nameof(outside)); return; }
        Check.Require(loss == null, loss ?? target);
        Check.Require(events.Single(e => (e.Mask & 0x800) != 0).Path == string.Empty, target);
        var departure = events.Single(e => (e.Mask & 0x40) != 0 && e.Path == source);
        var arrival = events.Single(e => (e.Mask & 0x80) != 0 && e.Path == target && e.Arrival);
        Check.Require(departure.Cookie != 0 && departure.Cookie == arrival.Cookie, nameof(arrival.Cookie));
        const string next = target + child + "/new";
        File.WriteAllText(Path.Combine(root, next), "observed");
        events.Clear();
        Check.Require(Drain(queue, events) == null && events.Any(e => e.Path == next), next);
        Interleaved(queue, root, target, source, child);

        // The rename and reuse can still land between the last empty read and native registration.
        Check.Require(queue.Read(out var empty) && empty.IsEmpty, nameof(queue.Read));
        Directory.Move(Path.Combine(root, source), Path.Combine(root, target));
        Directory.CreateDirectory(Path.Combine(root, source));
        Check.Require(queue.Watch(source, out _), source);
        Check.Require(Drain(queue, events) == "MapMove", "ambiguous watch labels survived the move");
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
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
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
        Check.Require(reader.Join(TimeSpan.FromSeconds(EngineSettings.QuietSeconds)), "Detached reader did not exit");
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
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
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

    internal sealed class PollLog(Action<string> receive) : ILog
    {
        public void Line(string text) => receive(text);
    }

    // No pump runs before attach: the parent creation or rename stays queued until the dependent move.
    internal static async Task MoveIntoNewOrRenamedParent(Context context, bool renamed)
    {
        using var disk = new TestStorage(context);
        const string source = "old/sub", target = "new/sub";
        Directory.CreateDirectory(Path.Combine(disk.Root, source));
        if (renamed) Directory.CreateDirectory(Path.Combine(disk.Root, "before"));
        var pair = disk.Pair("pair", disk.Root, "", new([], []), "", "");
        await using var observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        string? loss = null;
        observer.ObservationLost += (_, reason, _) => loss = reason;
        await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) { }
        if (renamed) disk.Files.Move(pair, "before", "new", disk.Files.Read(pair, "before"), caseOnly: false);
        else disk.Files.Folder(pair, "new", null);
        disk.Files.Move(pair, source, target, disk.Files.Read(pair, source), caseOnly: false);
        var moved = observer.Head();
        File.WriteAllText(Path.Combine(disk.Root, target, "child"), "observed");
        var changed = observer.Head();
        Check.Require(loss == null && changed.NextUsn > moved.NextUsn, loss ?? "moved subtree no longer observed");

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
                Check.Require(loss == null && events.Contains(LogLine.Of("Stage", "Observed", to, pair.Id + " watcher", "MovedTo")), loss ?? to);
            }
            foreach (var folder in order)
            {
                events.Clear();
                var leaf = PathNames.Child(folder, "child");
                File.WriteAllText(Path.Combine(disk.Root, leaf), "observed");
                File.Delete(Path.Combine(disk.Root, leaf));
                observer.Head();
                Check.Require(loss == null && events.Contains(LogLine.Of("Stage", "Observed", leaf, pair.Id + " watcher", "Delete")), loss ?? leaf);
            }
        }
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

    // Capture actual kernel records, then replay a legal interleaving without relying on scheduler timing.
    private static void Interleaved(InotifyQueue queue, string root, string from, string to, string child)
    {
        Directory.Move(Path.Combine(root, from), Path.Combine(root, to));
        var next = to + child + "/interleaved";
        File.WriteAllText(Path.Combine(root, "sibling"), from);
        File.WriteAllText(Path.Combine(root, next), to);
        var records = new List<byte[]>();
        while (true)
        {
            Check.Require(queue.Read(out var bytes), nameof(queue.Read));
            if (bytes.IsEmpty) break;
            while (!bytes.IsEmpty)
            {
                const int header = 4 * sizeof(uint);
                int size = header + BinaryPrimitives.ReadInt32LittleEndian(bytes[(header - sizeof(uint))..]);
                records.Add(bytes[..size].ToArray());
                bytes = bytes[size..];
            }
        }
        uint Mask(byte[] row) => BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(sizeof(uint)));
        string? Decode(byte[] row)
        {
            var bytes = row.AsSpan();
            Check.Require(queue.Decode(ref bytes, out var folder, out var name, out _, out _) == null, nameof(queue.Decode));
            return name == null ? null : PathNames.Child(folder, name);
        }
        Check.Require(Decode(records.Single(r => (Mask(r) & 0x40) != 0)) == from, from);
        Check.Require(queue.Read(out var empty) && empty.IsEmpty && queue.AwaitingDestination, nameof(queue.AwaitingDestination));
        Check.Require(!queue.Watch(to, out var moved), to); // The destination record is still in flight.
        var writes = records.Where(r => (Mask(r) & (0x40 | 0x80 | 0x800)) == 0).ToArray();
        var sibling = BinaryPrimitives.ReadInt32LittleEndian(writes.First());
        foreach (var row in writes.Where(r => BinaryPrimitives.ReadInt32LittleEndian(r) == sibling))
            Check.Require(Decode(row) == "sibling", nameof(sibling));
        Check.Require(Decode(records.Single(r => (Mask(r) & 0x80) != 0)) == to, to);
        Check.Require(queue.Maps(moved, to), to);
        var children = writes.Where(r => BinaryPrimitives.ReadInt32LittleEndian(r) != sibling).ToArray();
        Check.Require(children.Length != 0, next);
        foreach (var row in children) Check.Require(Decode(row) == next, next);
        var self = records.Single(r => (Mask(r) & 0x800) != 0);
        BinaryPrimitives.WriteUInt32LittleEndian(self.AsSpan(sizeof(uint)), Mask(self) | 0x40000000); // Replay IN_ISDIR even on kernels that omit it.
        Check.Require(Decode(self) == null, nameof(self));
    }

    private static string? Drain(InotifyQueue queue, List<(uint, uint, string, bool)> events)
    {
        while (queue.Read(out var bytes))
        {
            if (bytes.IsEmpty) return null;
            while (!bytes.IsEmpty)
            {
                // Inspect the kernel's bytes independently of the production pair decision.
                uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes[sizeof(uint)..]);
                uint cookie = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(2 * sizeof(uint))..]);
                if (queue.Decode(ref bytes, out var folder, out var name, out var arrival, out _) is { } reason) return reason;
                if (name != null || (mask & 0x800) != 0) events.Add((mask, cookie, name == null ? string.Empty : PathNames.Child(folder, name), arrival));
            }
        }
        return nameof(queue.Read);
    }
}
