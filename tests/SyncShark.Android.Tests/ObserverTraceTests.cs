using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

internal static class ObserverTraceTests
{
    internal static async Task Delete(TestHost world)
    {
        const string id = "pair", leaf = "deleted.txt";
        await world.Open(); await world.Add(id);
        var file = Path.Combine(world.Parent, leaf);
        File.WriteAllText(file, leaf);
        await world.Start(); await world.Settle();
        File.Delete(file);
        await world.Settle();
        // Only the directory move reaches the watcher; the child already exists outside its root.
        const string folder = "incoming", child = "child.txt";
        var staged = Directory.CreateDirectory(Path.Combine(world.Disk.Root, folder));
        File.WriteAllText(Path.Combine(staged.FullName, child), child);
        Directory.Move(staged.FullName, Path.Combine(world.Parent, folder));
        await world.Settle(); await world.Stop();
        string[] expected = [LogLine.Of("Stage", "Observed", leaf, id + " watcher", "Delete"),
            LogLine.Of("Stage", "Recorded", leaf, id + " watcher", "Absent"),
            LogLine.Of("Stage", "DecisionStart", leaf, id + " decision", "Compare"),
            LogLine.Of("Stage", "DecisionEnd", leaf, id + " decision", "DeleteRemote")];
        RequireSequence(world, expected);
        RequireSequence(world, [LogLine.Of("Stage", "Observed", folder, id + " watcher", "MovedTo"),
            LogLine.Of("Stage", "Recorded", folder + "/" + child, id + " walk", "Present")]);
    }

    internal static async Task Rename(TestHost world)
    {
        const string id = "pair", old = "old.txt", next = "new.txt";
        await world.Open(); await world.Add(id);
        File.WriteAllText(Path.Combine(world.Parent, old), old);
        await world.Start(); await world.Settle();
        var cloud = world.Accounts[id];
        var root = world.Definition(id).RemoteRoot;
        var original = cloud.Snapshot(root).Entries.Single().Facts!;
        var target = Path.Combine(world.Parent, next);
        File.Move(Path.Combine(world.Parent, old), target);
        await world.Settle();
        var renamed = cloud.Snapshot(root).Entries.Single();
        Check.Require(renamed.Path == root + "/" + next && renamed.Facts?.Id == original.Id, "Rename replaced the Dropbox file");
        File.Delete(target);
        await world.Settle(); await world.Stop();
        Check.Require(cloud.Snapshot(root).Entries.Length == 0, "Dropbox kept the deleted, renamed file");
        RequireSequence(world, [LogLine.Of("Stage", "Observed", old, id + " watcher", "MovedFrom"),
            LogLine.Of("Stage", "Observed", next, id + " watcher", "MovedTo"),
            LogLine.Of("Stage", "Recorded", next, id + " watcher", "Present"),
            LogLine.Of("Stage", "DecisionStart", next, id + " decision", "MoveMatch"),
            LogLine.Of("Stage", "DecisionEnd", next, id + " decision", "MoveRemote"),
            LogLine.Effect(nameof(Op.MoveRemote), next, old, nameof(Side.Remote), original.Size)]);
    }

    // The old name is known to the store only, so the arrival is the one event the observer gets.
    internal static async Task ArrivalOnly(TestHost world)
    {
        const string id = "pair", old = "before", next = "after", alias = "other";
        await world.Open(); await world.Add(id);
        var pair = world.Definition(id);
        var outside = Path.Combine(world.Disk.Root, old);
        File.WriteAllText(Path.Combine(pair.LocalRoot, old), old);
        var original = world.Disk.Files.Read(pair, old)!;
        File.Move(Path.Combine(pair.LocalRoot, old), outside);
        // A second recorded name may now hold a replacement. An inode match cannot retire it.
        File.WriteAllText(Path.Combine(pair.LocalRoot, alias), alias);
        // Linux limits.h: PATH_MAX is 4096 bytes with the NUL. One byte too many makes the lookup fail with ENAMETOOLONG, not ENOENT.
        const int pathMax = 4096, component = 200;
        var length = pathMax - pair.LocalRoot.Length - 1;
        var unreadable = string.Concat(Enumerable.Range(1, length).Select(i => i % component == 0 && i != length ? '/' : 'x'));
        ItemRow? Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(path));
        var loss = await Observe(world, pair, async () =>
        {
            await world.Store.Observed.ApplyLocalAsync(id, [new(old, original), new(alias, original), new(unreadable, original)], null, default);
            File.Move(outside, Path.Combine(pair.LocalRoot, next));
        });
        Check.Require(loss == null && Row(old)?.Local == null && Row(alias)?.Local != null && Row(next)?.Local == original, loss ?? "Arrival did not place both file names");
        Check.Require(Row(unreadable) is { Local: { IsFolder: false, Size: -1 }, LastError: nameof(TextKey.FailLocalUnreadable) }, "An old name that cannot be read got no notice");

        // Below a shorter root the same name can be read again, and nothing stands there.
        var shorter = pair with { LocalRoot = Path.Combine(world.Disk.Root, "p") };
        Directory.Move(pair.LocalRoot, shorter.LocalRoot);
        loss = await Observe(world, shorter, () => File.AppendAllTextAsync(Path.Combine(shorter.LocalRoot, next), next));
        Check.Require(loss == null && Row(next)?.Local?.Size > original.Size && Row(unreadable) is null or { Local: null, LastError: null }, loss ?? "The notice stayed after the old name could be read");
    }

    // Walks, makes the change while nothing is attached, and attaches: one observation of exactly that change. Returns a loss.
    private static async Task<string?> Observe(TestHost world, PairDef pair, Func<Task> change)
    {
        await using ILocalObserver observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var scope = new PathScope(pair, DriveType.Fixed);
        var start = observer.Head();
        await foreach (var _ in observer.WalkAsync(pair, scope, null, default)) { }
        await change();
        string? loss = null;
        await observer.AttachAsync(pair, () => scope, start, () => { }, (reason, _) => loss = reason, default);
        return loss;
    }

    internal static async Task LiteralName(TestHost world)
    {
        const string id = "pair", leaf = "\u212a.txt";
        await world.Open(); await world.Add(id);
        var pair = world.Definition(id);
        var settings = SettingsParser.Load();
        await using var observer = new ChangeObserver(world.Store.Observed, settings, world.Disk.Files);
        var scope = new PathScope(pair, DriveType.Fixed);
        var start = observer.Head();
        await foreach (var _ in observer.WalkAsync(pair, scope, null, default)) { }
        // Queue the composed key first. An ordinary write must not inherit that spelling.
        var alias = Path.Combine(pair.LocalRoot, PathNames.Composed(leaf));
        File.WriteAllBytes(alias, []);
        File.Delete(alias);
        File.WriteAllBytes(Path.Combine(pair.LocalRoot, leaf), [1]);
        var present = LogLine.Of("Stage", "Recorded", leaf, id + " watcher", "Present");
        bool recorded = false;
        string? loss = null;
        observer.SetTrace(pair, new(id, new PollLog(line => { if (line == present) recorded = true; }), settings.StoreBatchRows));
        await observer.AttachAsync(pair, () => scope, start, () => { }, (reason, _) => loss = reason, default);
        Check.Require(loss == null && recorded && world.Store.Pairs.Find(id, PathNames.Key(leaf))?.Local is { Size: 1 },
            loss ?? "Lost literal watcher name");

        // Shared storage can alias the Kelvin sign to K. Private storage distinguishes them but cannot bind a watcher.
        var unbound = pair with { LocalRoot = world.Disk.State, Roots = null };
        File.WriteAllBytes(Path.Combine(unbound.LocalRoot, leaf), []);
        Check.Require(LocalInventory.Read(unbound, leaf) == null &&
            LocalInventory.Lookup(unbound, leaf) is { Path: leaf, Facts.Size: 0 }, "Watcher used the composed spelling");
    }

    internal static void RequireSequence(TestHost world, string[] expected)
    {
        var matched = 0;
        foreach (var path in Directory.EnumerateFiles(world.Disk.State, ResourceNames.LogPattern))
        {
            matched = 0;
            foreach (var line in File.ReadLines(path))
                if (line.EndsWith(LogLine.FieldSeparator + expected[matched], StringComparison.Ordinal) && ++matched == expected.Length) return;
        }
        throw new InvalidDataException("Missing ordered observation trace: " + expected[matched]);
    }
}
