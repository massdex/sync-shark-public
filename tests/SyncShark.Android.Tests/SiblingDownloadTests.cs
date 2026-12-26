using SyncShark.Android.Storage;
using SyncShark.Dropbox;

namespace SyncShark.Android.Tests;

/// <summary>Downloads into one new folder run together and stop together on a full disk.</summary>
internal static class SiblingDownloadTests
{
    internal static async Task SiblingDownloads(Context context, bool full)
    {
        await using var world = new TestHost(context);
        var clock = new Cases.Tests.TestDoubles.FakeTimeProvider();
        var cloud = new FakeDropbox(clock);
        const string id = "pair", folder = "tree";
        await world.Open();
        await world.Add(id, account: cloud);
        var pair = world.Definition(id);
        var children = new Dictionary<string, byte[]> { [folder + "/first"] = [1, 2], [folder + "/second"] = [3, 4] };
        string Remote(string path) => PathNames.RootedDropboxPath(pair.RemoteRoot, path);
        var parent = cloud.User.CreateFolder(Remote(folder));
        var versions = children.ToDictionary(e => e.Key, e => cloud.User.Create(Remote(e.Key), e.Value));
        await world.Store.Observed.ApplyRemoteAsync(id, [new(folder, parent), .. versions.Select(e => new RemoteSeen(e.Key, e.Value))], null, default);
        ItemRow Row(string path) => world.Store.Pairs.Find(id, PathNames.Key(path))!;
        var scope = new PathScope(pair);
        var actor = new Core.Act.Actor(pair, () => scope, world.Store.Observed, world.Store.Base, world.Disk.Files,
            cloud, cloud, SettingsParser.Load(), world, clock, () => throw new InvalidDataException("Unexpected relist"));
        Step[] plan = [new(Op.CreateLocalFolder, Row(folder)), .. children.Keys.Select(path => new Step(Op.Download, Row(path)))];
        var noSpace = new IOException("Stage full", global::Android.Systems.OsConstants.Enospc);
        int bodies = 0;
        cloud.DuringDownload = () => {
            Check.Require(Row(folder).Base?.RemoteId == parent.Id, "Child started before the parent committed");
            if (full && Interlocked.Increment(ref bodies) == children.Count) throw noSpace;
        };
        try
        {
            await StageLimit.Run("sibling downloads overlap", ct => RunTogether(actor, plan, cloud, clock, ct));
            Check.Require(!full, "Missing disk-full failure");
        }
        catch (InsufficientSpaceException e) when (full && e.InnerException == noSpace)
        {
            var pending = await world.Store.Observed.DirtyKeysAsync(id, default).SingleAsync();
            var missing = children.Keys.Select(Row).Single(row => row.Base == null);
            Check.Require(pending.Key == missing.Key && !pending.Ignored && pending.NextTryMs != long.MaxValue &&
                !File.Exists(Path.Combine(pair.LocalRoot, missing.Path)), "Failed sibling was published or not left for retry");
            cloud.DuringDownload = null;
            await actor.RunAsync([new(Op.Download, missing)], true, default);
        }
        foreach (var (path, bytes) in children)
            Check.Require((await File.ReadAllBytesAsync(Path.Combine(pair.LocalRoot, path))).SequenceEqual(bytes) &&
                Row(path).Base?.RemoteRev == versions[path].Rev && (await cloud.ReadOneAsync(Remote(path), default)).Facts == versions[path], path);
        Check.Require(!Directory.EnumerateFiles(pair.LocalRoot).Any(), "Leaked sibling stage");
    }

    // Hold the provider's first reply until both siblings are executing. A serial group cannot release this gate.
    private static async Task RunTogether(Core.Act.Actor actor, Step[] plan, FakeDropbox cloud, Cases.Tests.TestDoubles.FakeTimeProvider clock, CancellationToken ct)
    {
        var activity = PairActivitySlot.Current.Value = new PairActivitySlot();
        cloud.Faults.Add(new(nameof(IRemoteReader.DownloadAsync), 0, 1, FaultKind.RateLimited));
        var paths = plan.Where(s => s.Op == Op.Download).Select(s => s.Row.Path).ToHashSet();
        var batch = actor.RunAsync(plan, true, ct);
        bool overlapped = false;
        while (!batch.IsCompleted)
        {
            if (!overlapped) overlapped = paths.SetEquals(activity.Files.Select(f => f.Path));
            if (overlapped) clock.AdvanceToNextTimer();
            await Task.Yield();
        }
        await batch;
        Check.Require(overlapped, "Sibling downloads did not overlap");
    }
}
