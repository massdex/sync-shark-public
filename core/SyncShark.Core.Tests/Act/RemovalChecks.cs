using SyncShark.Core.Act;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Act;

/// <summary>A confirmed removal finished item by item and the complete-look folder test.</summary>
internal static class RemovalChecks
{
    private sealed class Sink : ILog { public void Line(string text) { } }

    // Dropbox side: one folder whose listing pages are scripted; deletes are recorded.
    private sealed class Pages(params RemotePage[] pages) : IRemoteReader, IRemoteWriter
    {
        public List<DeleteItem> Deletes { get; } = [];
        public string Provider => "fixture";
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => null;
        public int UploadBatchMaximum => 1;
        public Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct) => Task.FromResult(new RemoteSeen(remotePath, new RemoteFacts(true, "fid", null, null, 0, 0)));
        public async IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool retry = true) { foreach (var page in pages) { await Task.Yield(); yield return page; } }
        public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) { Deletes.AddRange(items); return Task.FromResult<IReadOnlyList<WriteResult>>(items.Select(_ => new WriteResult(Outcome.Done, null, null, null)).ToArray()); }
        public Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct) => throw new NotSupportedException();
        public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) => throw new NotSupportedException();
        public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct) => throw new NotSupportedException();
        public IContentHash NewHash() => new SyncShark.Dropbox.ContentHash();
        public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => throw new NotSupportedException();
    }

    // Local files that cannot read anything: the platform could not say whether the item exists.
    private sealed class Denied(ILocalFiles files) : TestDoubles.PortableNames(files)
    {
        public override string LocalPath(string path) => PathNames.NormalizeRelative(path);
        public override LocalFacts? Read(PairDef pair, string path) => throw new UnauthorizedAccessException(path);
        public override bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => throw new UnauthorizedAccessException(path);
    }

    private static async Task RecycleUsesStoredDriveType(ILocalFiles files, PairDef pair)
    {
        var drive = new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!);
        Check.Require(drive.DriveType == DriveType.Fixed && drive.DriveFormat == "NTFS", "Recycle check needs a fixed NTFS volume");
        var path = Path.Combine(pair.LocalRoot, "held");
        var original = "original"u8.ToArray();
        File.WriteAllBytes(path, original);
        var expected = files.Read(pair, "held")!;
        // Only the removable bin needs delete access before cancellation, which this reader denies.
        using var held = File.OpenRead(path);
        var cancelled = new CancellationToken(canceled: true);
        foreach (var type in new DriveType?[] { DriveType.Fixed, null, DriveType.Removable })
        {
            try
            {
                await files.Recycle(pair with { LocalDriveType = type }, "held", expected, cancelled);
                throw new InvalidDataException("Recycle ignored cancellation");
            }
            catch (OperationCanceledException e) when (e.CancellationToken == cancelled)
            {
                Check.Require(type != DriveType.Removable, "Recycle ignored the pairing's removable drive type");
            }
            catch (IOException e) when (type == DriveType.Removable && LocalErrors.Cause(e, TextKey.RecycleFailed) == TextKey.FailLocalInUse) { }
            Check.Require(File.ReadAllBytes(path).SequenceEqual(original), "Recycle changed the held file");
        }
    }

    public static async Task Run()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var root = Directory.CreateDirectory(Path.Combine(dir.FullName, "pair")).FullName;
            var pair = LocalFeed.LocalWalkChecks.Pair(root);
            var impostor = dir.CreateSubdirectory("other");
            var leaf = Path.Combine(impostor.FullName, "leaf"); File.WriteAllText(leaf, "original");
            var expected = SyncShark.Core.LocalFeed.LocalStat.Read(leaf)!;
            ILocalFiles files = new LocalWrites();
            await RecycleUsesStoredDriveType(files, pair);
            foreach (var type in new[] { DriveType.Fixed, DriveType.Removable }) {
                var classified = pair with { LocalDriveType = type };
                using (var target = new LocalWrites.Target(classified, "leaf"))
                    Check.Require(PathScope.EffectiveType(target.Full, target.LocalDriveType) == type, "Held target lost the pairing's bin");
                var stale = classified with { LocalRoot = impostor.FullName };
                try { await files.Recycle(stale, "leaf", expected, default); throw new InvalidDataException("Recycled under a replacement root"); }
                catch (ChangedUnderneathException) { }
                using var hash = new SyncShark.Dropbox.ContentHash();
                try { await files.Place(stale, "leaf", new(false,"file","rev","hash",0,0), expected, Stream.Null, hash, () => Task.FromResult(true), default);
                    throw new InvalidDataException("Replaced under a different root"); }
                catch (ChangedUnderneathException) { }
                Check.Require(File.ReadAllText(leaf) == "original", "Stored classification authorized an impostor");
            }
            await using var db = await Db.OpenAsync(Path.Combine(dir.FullName, "state.db"), default);
            await db.Pairs.AddAsync(pair, default);
            string Full(string p) => Path.Combine(root, p);
            Directory.CreateDirectory(Full("F/S"));
            foreach (var name in new[] { "F/a.txt", "F/b.txt", "F/S/d.txt", "Other/a.txt" }) { Directory.CreateDirectory(Path.GetDirectoryName(Full(name))!); File.WriteAllText(Full(name), name); }
            // Recorded and clean at the Save commit: F, F/S and three files; a sibling rule's identical old rows are never touched.
            foreach (var name in new[] { "F", "F/S", "F/a.txt", "F/b.txt", "F/S/d.txt", "Other", "Other/a.txt" })
            {
                var facts = SyncShark.Core.LocalFeed.LocalStat.Read(Full(name))!;
                await db.Observed.ApplyLocalAsync(pair.Id, [new(name, facts)], null, default);
                var row = db.Pairs.Find(pair.Id, PathNames.Key(name))!;
                await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, facts, new RemoteFacts(facts.IsFolder, "r-" + name, facts.IsFolder ? null : "rev", facts.IsFolder ? null : "h", facts.Size, 1), null, null, 0)], default);
            }
            File.WriteAllText(Full("F/b.txt"), "changed after the Save");
            File.WriteAllText(Full("F/new.txt"), "never synced");
            var rootId = SyncShark.Core.LocalFeed.LocalStat.Read(Full("F"))!.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var stub = new Pages();
            var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base,new LocalWrites(), stub, stub, SettingsParser.Load(), new Sink(), TimeProvider.System, () => { });
            Check.Require(await actor.RemoveAsync(new("F", Side.Local, rootId), false, () => false, default) == null && File.Exists(Full("F/a.txt")), "A removal whose entry a later Save deleted must stop before any item");
            var left = await actor.RemoveAsync(new("F", Side.Local, rootId), false, () => true, default);
            Check.Require(!File.Exists(Full("F/a.txt")) && !File.Exists(Full("F/S/d.txt")) && !Directory.Exists(Full("F/S")), "Pinned items matching their saved version are removed, an emptied folder last");
            Check.Require(File.Exists(Full("F/b.txt")) && File.Exists(Full("F/new.txt")) && Directory.Exists(Full("F")) && left == 2, $"Changed and never-synced items stay, so the root stays: left {left}");
            Check.Require(File.Exists(Full("Other/a.txt")), "A sibling with identical old rows is never touched");
            File.Delete(Full("F/b.txt")); File.Delete(Full("F/new.txt"));
            var replaced = await actor.RemoveAsync(new("F", Side.Local, "999"), false, () => true, default);
            Check.Require(replaced == 1 && Directory.Exists(Full("F")), $"A replacement root folder is never removed: left {replaced}");
            Check.Require(await actor.RemoveAsync(new("F", Side.Local, rootId), false, () => true, default) == 0 && !Directory.Exists(Full("F")), "The confirmed root goes once a complete look finds it empty");
            // The fast path removes a clean folder that both sides hold, ignored content included, but only while the removal is still confirmed.
            Directory.CreateDirectory(Full("H")); File.WriteAllText(Full("H/a.txt"), "a"); File.WriteAllText(Full("H/~$lock"), "ignored");
            foreach (var name in new[] { "H", "H/a.txt" })
            {
                var facts = SyncShark.Core.LocalFeed.LocalStat.Read(Full(name))!;
                await db.Observed.ApplyLocalAsync(pair.Id, [new(name, facts)], null, default);
                await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, new RemoteFacts(facts.IsFolder, "r-" + name, facts.IsFolder ? null : "rev", facts.IsFolder ? null : "h", facts.Size, 1))], null, default);
                var row = db.Pairs.Find(pair.Id, PathNames.Key(name))!;
                await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
            }
            var hId = SyncShark.Core.LocalFeed.LocalStat.Read(Full("H"))!.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            int asks = 0;
            Check.Require(await actor.RemoveAsync(new("H", Side.Local, hId), true, () => ++asks < 2, default) == null && File.Exists(Full("H/~$lock")),
                "A removal cancelled during the fast path still ran");
            Check.Require(await actor.RemoveAsync(new("H", Side.Local, hId), true, () => true, default) == 0 && !Directory.Exists(Full("H")),
                "A confirmed removal of a clean two-sided folder did not take it whole, ignored content included");
            // A folder with no record (something reappeared after the first removal) is not removed whole; it stays with the notice.
            Directory.CreateDirectory(Full("J")); File.WriteAllText(Full("J/new.txt"), "new");
            await db.Observed.ApplyLocalAsync(pair.Id, [new("J", SyncShark.Core.LocalFeed.LocalStat.Read(Full("J")))], null, default);
            var jId = SyncShark.Core.LocalFeed.LocalStat.Read(Full("J"))!.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Check.Require(await actor.RemoveAsync(new("J", Side.Local, jId), true, () => true, default) == 1 && File.Exists(Full("J/new.txt")), "A reappeared folder was removed whole");
            // An unreadable item is never counted as already removed, even where the platform's own existence probe says no.
            Directory.CreateDirectory(Full("K")); File.WriteAllText(Full("K/a.txt"), "a");
            foreach (var name in new[] { "K", "K/a.txt" })
            {
                var facts = SyncShark.Core.LocalFeed.LocalStat.Read(Full(name))!;
                await db.Observed.ApplyLocalAsync(pair.Id, [new(name, facts)], null, default);
                var row = db.Pairs.Find(pair.Id, PathNames.Key(name))!;
                await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, facts, new RemoteFacts(facts.IsFolder, "r-" + name, facts.IsFolder ? null : "rev", facts.IsFolder ? null : "h", facts.Size, 1), null, null, 0)], default);
            }
            var kId = SyncShark.Core.LocalFeed.LocalStat.Read(Full("K"))!.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Directory.Delete(Full("K"), true); // Hidden from the probe, as an inaccessible folder is on a platform without access.
            var failures = new List<string>();
            var denied = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base, new Denied(new LocalWrites()), stub, stub, SettingsParser.Load(), new Loop.RepairChecks.Log(failures.Add), TimeProvider.System, () => { });
            var unread = await denied.RemoveAsync(new("K", Side.Local, kId), false, () => true, default);
            Check.Require(unread == 2, $"An item the local files could not read was counted as removed: left {unread}");
            Check.Require(failures.SequenceEqual(new[] { "K/a.txt", "K" }.Select(path =>
                LogLine.Of("Failed", "RemoveAsync", path, "UnauthorizedAccessException: " + path, "Transient"))), "Missing removal error or wrong item");
            // Dropbox: a first page that is empty but has more entries is not empty.
            var more = new Pages(new RemotePage([], "c1", true), new RemotePage([new("/Pair/F/x", new RemoteFacts(false, "x", "r", "h", 1, 1))], "c2", false));
            var remoteActor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base,new LocalWrites(), more, more, SettingsParser.Load(), new Sink(), TimeProvider.System, () => { });
            Check.Require(await remoteActor.RemoveAsync(new("G", Side.Remote, "fid"), false, () => true, default) == 1 && more.Deletes.Count == 0, "A first empty page with more to come is not an empty folder");
            var empty = new Pages(new RemotePage([], "c1", true), new RemotePage([], "c2", false));
            var run = new List<string>(); var app = new List<string>();
            var emptyActor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base,new LocalWrites(), empty, empty, SettingsParser.Load(), new Loop.RepairChecks.Log(run.Add), TimeProvider.System, () => { }, new Loop.RepairChecks.Log(app.Add));
            Check.Require(await emptyActor.RemoveAsync(new("G", Side.Remote, "fid"), false, () => true, default) == 0 && empty.Deletes.Single().ParentRev == null, "Every page empty: the folder is deleted");
            Check.Require(run.Count == 0 && app.SequenceEqual([LogLine.Of("Issue", "RemoveAsync", "G", pair.Id, "DeleteAsync")]), "Successful removal must appear only in process diagnostics");
        }
        finally { dir.Delete(true); }
    }
}
