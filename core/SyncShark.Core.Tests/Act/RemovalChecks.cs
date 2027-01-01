using SyncShark.Core.Act;

namespace SyncShark.Core.Tests.Act;

/// <summary>A confirmed removal finished item by item and the complete-look folder test.</summary>
internal static class RemovalChecks
{
    private sealed class Sink : ILog { public void Line(string text) { } }

    // Dropbox side: one folder whose listing pages are scripted; deletes are recorded.
    private sealed class Pages(params RemotePage[] pages) : IRemoteReader, IRemoteWriter
    {
        public List<DeleteItem> Deletes { get; } = [];
        // What another client or the user does while the nth delete waits for its turn, before the last check.
        public Action<int>? WhileWaiting;
        public bool Offline;
        public Func<string, RemoteFacts?> Seen = _ => new RemoteFacts(true, "fid", null, null, 0, 0);
        private int waits;
        public string Provider => "fixture";
        public IRemoteReader ForObserver() => this;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => null;
        public int UploadBatchMaximum => 1;
        public Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct) => Task.FromResult(new RemoteSeen(remotePath, Seen(remotePath)));
        public async IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool retry = true) { foreach (var page in pages) { await Task.Yield(); yield return page; } }
        public async Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct)
        {
            WhileWaiting?.Invoke(++waits);
            if (Offline) return items.Select(_ => new WriteResult(Outcome.Transient, null, nameof(TextKey.DropboxRefused), null)).ToArray();
            foreach (var item in items) if (await FakeDropbox.Stopped(item, ct) is { } stopped) return items.Select(_ => stopped).ToArray();
            Deletes.AddRange(items);
            return items.Select(_ => new WriteResult(Outcome.Done, null, null, null)).ToArray();
        }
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

    // Local files that refuse to read this folder so many times.
    private sealed class FolderUnread(ILocalFiles files, string folder, int refusals) : TestDoubles.PortableNames(files)
    {
        private int left = refusals;
        public override LocalFacts? Read(PairDef pair, string path) => PathNames.Same(path, folder) && left-- > 0 ? throw new UnauthorizedAccessException(path) : base.Read(pair, path);
    }

    // Local files whose pair folder goes away at this look at one of its items and stays away until it is back.
    private sealed class RootAway(ILocalFiles files, int look) : TestDoubles.PortableNames(files), ILocalFiles
    {
        internal int looks;
        internal volatile bool Away;
        public override LocalFacts? Read(PairDef pair, string path)
        {
            if (++looks == look) Away = true;
            return Away ? throw LocalErrors.RootFailure(pair.LocalRoot, TextKey.LocalRootMissing) : base.Read(pair, path);
        }
        (long Volume, string FileId, DriveType? Type) ILocalFiles.RootIdentity(string path) => Away ? throw new DirectoryNotFoundException(path) : RootIdentity(path);
    }

    private static Actor Engine(Db db, PairDef pair, IRemoteReader reader, IRemoteWriter writer, ILocalFiles? files = null, ILog? log = null, ILog? appLog = null, IObservedStore? observed = null) =>
        new(pair, () => new(pair, DriveType.Fixed), observed ?? db.Observed, db.Base, files ?? Convergence.PcUser.Device(), reader, writer, SettingsParser.Load(), log ?? new Sink(), TimeProvider.System, () => { }, appLog);

    // The removal of this item as the user confirmed it: bound to the item the store knows on that side.
    private static PendingRemoval Confirmed(Db db, PairDef pair, string name, Side side)
    {
        var row = db.Pairs.Find(pair.Id, PathNames.Key(name))!;
        return new(name, side, side == Side.Local ? row.Local!.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture) : row.Remote!.Id);
    }

    // Records the item as synced with these two copies. Unless observed, the feed has not told of the Dropbox copy.
    private static async Task Synced(Db db, PairDef pair, string name, LocalFacts local, RemoteFacts remote, bool observed = true)
    {
        await db.Observed.ApplyLocalAsync(pair.Id, [new(name, local)], null, default);
        if (observed) await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], null, default);
        await db.Base.RecordAsync(pair.Id, [new(db.Pairs.Find(pair.Id, PathNames.Key(name))!, RecordKind.Synced, local, remote, null, null, 0)], default);
    }

    // The Dropbox copies of the items that Mirrored recorded.
    private static Pages Mirror() => new() { Seen = path => path.TrimStart('/') is var name && name.EndsWith(".txt", StringComparison.Ordinal) ? new(false, "r-" + name, "rev", "h", 1, 1) : new(true, "r-" + name, null, null, 0, 0) };

    // Records items that lie on the PC as synced with their copies in Mirror.
    private static async Task Mirrored(Db db, PairDef pair, bool observed, params string[] names)
    {
        foreach (var name in names)
        {
            var facts = SyncShark.Core.LocalFeed.LocalStat.Read(Path.Combine(pair.LocalRoot, name))!;
            await Synced(db, pair, name, facts, new(facts.IsFolder, "r-" + name, facts.IsFolder ? null : "rev", facts.IsFolder ? null : "h", facts.Size, 1), observed);
        }
    }

    private static async Task CancelledRecycle(Db db, PairDef pair)
    {
        ILocalFiles files = Convergence.PcUser.Device();
        var path = Path.Combine(pair.LocalRoot, "leaf"); File.WriteAllText(path, "original");
        var cancelled = new CancellationToken(canceled: true);
        try { await files.Recycle(pair, "leaf", files.Read(pair, "leaf")!, cancelled); throw new InvalidDataException("Recycle ignored cancellation"); }
        catch (OperationCanceledException e) when (e.CancellationToken == cancelled) { }
        Check.Require(File.ReadAllText(path) == "original", "A cancelled recycle changed the file");
    }

    // Another folder now stands at the pair's place: nothing in it is removed or replaced.
    private static async Task ReplacedRoot(Db db, PairDef pair)
    {
        ILocalFiles files = Convergence.PcUser.Device();
        var stale = pair with { LocalRoot = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "other")).FullName };
        var leaf = Path.Combine(stale.LocalRoot, "leaf"); File.WriteAllText(leaf, "original");
        var expected = SyncShark.Core.LocalFeed.LocalStat.Read(leaf)!;
        try { await files.Recycle(stale, "leaf", expected, default); throw new InvalidDataException("Recycled under a replacement root"); }
        catch (ChangedUnderneathException) { }
        using var hash = new SyncShark.Dropbox.ContentHash();
        try { await files.Place(stale, "leaf", new(false, "file", "rev", "hash", 0, 0), expected, Stream.Null, hash, () => Task.FromResult(true), default); throw new InvalidDataException("Replaced under a different root"); }
        catch (ChangedUnderneathException) { }
        Check.Require(File.ReadAllText(leaf) == "original", "A replacement root lost its file");
    }

    // The copy the PC keeps: a removal in Dropbox takes only what the PC holds too.
    private static LocalFacts OnPc(PairDef pair, string name, bool folder)
    {
        var path = Path.Combine(pair.LocalRoot, name);
        if (folder) Directory.CreateDirectory(path); else File.WriteAllBytes(path, [1]);
        return SyncShark.Core.LocalFeed.LocalStat.Read(path)!;
    }

    // The kept side is read again at the removal: a file it lost or changed, one without a record, and one Dropbox cannot tell about stays on the other side.
    // A file that waits although both sides hold the recorded version goes.
    private static async Task KeptSideDecides(Db db, PairDef pair)
    {
        foreach (var side in new[] { Side.Local, Side.Remote }) foreach (var proven in new[] { false, true })
        {
            var name = "kept-" + side + proven; var cloud = new FakeDropbox(TimeProvider.System);
            foreach (var file in new[] { "", "/gone.txt", "/newer.txt", "/unrecorded.txt", "/waits.txt" })
            {
                var remote = file == "" ? cloud.User.CreateFolder("/" + name) : cloud.User.Create("/" + name + file, [1]);
                var local = OnPc(pair, name + file, file == "");
                if (side == Side.Local && file == "/gone.txt") cloud.User.Delete("/" + name + file);
                if (side == Side.Local && file == "/newer.txt") cloud.User.Edit("/" + name + file, [2, 3]);
                if (side == Side.Remote && file == "/gone.txt") File.Delete(Path.Combine(pair.LocalRoot, name + file));
                if (side == Side.Remote && file == "/newer.txt") File.WriteAllBytes(Path.Combine(pair.LocalRoot, name + file), [2, 3]);
                await db.Observed.ApplyLocalAsync(pair.Id, [new(name + file, local)], null, default); await db.Observed.ApplyRemoteAsync(pair.Id, [new(name + file, remote)], null, default);
                var row = db.Pairs.Find(pair.Id, PathNames.Key(name + file))!;
                if (file != "/unrecorded.txt") await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0, Again: file == "/waits.txt")], default);
                // What the feed knew when the Save hid the folder.
                if (proven && side == Side.Local && file == "/gone.txt") await db.Observed.ApplyRemoteAsync(pair.Id, [new(name + file, null)], null, default);
                if (proven && side == Side.Local && file == "/newer.txt") await db.Observed.ApplyRemoteAsync(pair.Id, [new(name + file, (await cloud.ReadOneAsync("/" + name + file, default)).Facts)], null, default);
            }
            var actor = Engine(db, pair, cloud, cloud);
            var left = await actor.RemoveAsync(Confirmed(db, pair, name, side), proven, () => true, default);
            async Task<bool> There(string file) => side == Side.Local ? File.Exists(Path.Combine(pair.LocalRoot, name + file)) : (await cloud.ReadOneAsync("/" + name + file, default)).Facts != null;
            Check.Require(await There("/gone.txt") && await There("/newer.txt") && await There("/unrecorded.txt") && !await There("/waits.txt") && left == 3,
                $"{name}: gone {await There("/gone.txt")}, newer {await There("/newer.txt")}, unrecorded {await There("/unrecorded.txt")}, waits {await There("/waits.txt")}, left {left}");
        }
    }

    private sealed class Steps : ILog
    {
        internal readonly List<string> Seen = [];
        public void Line(string text) => Seen.Add(text);
    }

    // What only the kept side has in the folder does not stand against the one step, as nothing of it can go. An item that could not be read does, and so
    // does a file that was edited on the other side or is new there: it stays, and the folder with it.
    private static async Task OneStepBesideKept(Db db, PairDef pair)
    {
        await Check.All([.. new[] { Side.Local, Side.Remote }.SelectMany(side => new[] { "nothing", "unread", "edited", "new" }.Select(also => new Check($"{side}, {also}", () => One(side, also))))]);

        async Task One(Side side, string also)
        {
            var name = "beside-" + side + also;
            var cloud = new FakeDropbox(TimeProvider.System);
            foreach (var path in new[] { name, name + "/a.txt", name + "/b.txt" })
            {
                var remote = path == name ? cloud.User.CreateFolder("/" + path) : cloud.User.Create("/" + path, [1]);
                await Synced(db, pair, path, OnPc(pair, path, remote.IsFolder), remote);
            }
            // The user writes a file on one side, and its feed tells of it.
            async Task Write(Side at, string file, byte[] bytes)
            {
                var path = name + file;
                if (at == Side.Local)
                {
                    File.WriteAllBytes(Path.Combine(pair.LocalRoot, path), bytes);
                    await db.Observed.ApplyLocalAsync(pair.Id, [new(path, SyncShark.Core.LocalFeed.LocalStat.Read(Path.Combine(pair.LocalRoot, path)))], null, default);
                    return;
                }
                var there = (await cloud.ReadOneAsync("/" + path, default)).Facts;
                await db.Observed.ApplyRemoteAsync(pair.Id, [new(path, there == null ? cloud.User.Create("/" + path, bytes) : cloud.User.Edit("/" + path, bytes))], null, default);
            }
            var kept = side == Side.Local ? Side.Remote : Side.Local;
            await Write(kept, "/kept.txt", [1]);
            if (also == "unread" && kept == Side.Local) await db.Observed.ApplyLocalAsync(pair.Id, [new(name + "/unread.txt", LocalFacts.Unread(false))], null, default);
            if (also == "unread" && kept == Side.Remote) await db.Observed.ApplyRemoteAsync(pair.Id, [new(name + "/unread.txt", new(false, "u", null, null, -1, 0))], null, default);
            if (also == "edited") await Write(side, "/a.txt", [2, 3]);
            if (also == "new") await Write(side, "/mine.txt", [4]);
            var steps = new Steps();
            var left = await Engine(db, pair, cloud, cloud, appLog: steps).RemoveAsync(Confirmed(db, pair, name, side), true, () => true, default);
            async Task<bool> There(Side at, string file) => at == Side.Local ? File.Exists(Path.Combine(pair.LocalRoot, name + file)) : (await cloud.ReadOneAsync("/" + name + file, default)).Facts != null;
            var whole = also == "nothing";
            Check.Require(steps.Seen.Count == 1 == whole, $"{name}: {steps.Seen.Count} steps: {string.Join(" | ", steps.Seen)}");
            Check.Require(await There(kept, "/a.txt") && await There(kept, "/b.txt") && await There(kept, "/kept.txt"), name + ": the kept side lost a file");
            Check.Require(await There(side, "/a.txt") == (also == "edited") && await There(side, "/mine.txt") == (also == "new") && !await There(side, "/b.txt") && left == (also switch { "edited" => 2, "new" => 1, _ => 0 }),
                $"{name}: on the other side a {await There(side, "/a.txt")}, b {await There(side, "/b.txt")}, new {await There(side, "/mine.txt")}, left {left}");
        }
    }

    // Three folders that cannot go whole although every known item in them is the same on both sides: the folder above was not listed, so a file nobody
    // has seen can lie inside; Dropbox refuses that many files at once; the PC does not move the folder. Item by item only the unseen file stays.
    private static async Task WholeIsRefused(Db db, PairDef pair)
    {
        foreach (var reason in new[] { "unlisted", "too-many", "unmovable" })
        {
            var name = "above-" + reason + "/f"; var cloud = new FakeDropbox(TimeProvider.System); var side = reason == "too-many" ? Side.Remote : Side.Local;
            foreach (var path in new[] { "above-" + reason, name, name + "/a.txt" })
            {
                var remote = path.EndsWith(".txt", StringComparison.Ordinal) ? cloud.User.Create("/" + path, [1]) : cloud.User.CreateFolder("/" + path);
                await Synced(db, pair, path, OnPc(pair, path, remote.IsFolder), remote);
            }
            if (reason == "unlisted") { OnPc(pair, name + "/unseen.txt", false); await db.Observed.ApplyLocalAsync(pair.Id, [new("above-unlisted", LocalFacts.Unread(true))], null, default); }
            var asked = 0;
            var writer = new ActorChecks.Provider { Delete = async item => ++asked == 1 ? new(Outcome.Permanent, null, nameof(TextKey.FailDropboxTooManyFiles), null) : (await cloud.DeleteAsync([item], default)).Single() };
            ILocalFiles files = reason == "unmovable" ? new FolderHeld(Convergence.PcUser.Device()) : Convergence.PcUser.Device();
            var actor = Engine(db, pair, cloud, writer, files);
            var left = await actor.RemoveAsync(Confirmed(db, pair, name, side), true, () => true, default);
            var known = side == Side.Local ? File.Exists(Path.Combine(pair.LocalRoot, name, "a.txt")) : (await cloud.ReadOneAsync("/" + name, default)).Facts != null;
            Check.Require(!known && left == (reason == "unlisted" ? 1 : 0) && (reason != "unlisted" || File.Exists(Path.Combine(pair.LocalRoot, name, "unseen.txt"))), $"{reason}: the known item stayed {known}, left {left}");
        }
    }

    // Local files that refuse to move a folder that still holds something, as Windows does while a program has a file in it open.
    private sealed class FolderHeld(ILocalFiles files) : TestDoubles.PortableNames(files), ILocalFiles
    {
        Task<(string Entry, string Path)?> ILocalFiles.Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash) =>
            expected.IsFolder && HasEntries(pair, path) ? throw new ItemFailedException(path, TextKey.RecycleFailed, null) : Recycle(pair, path, expected, ct, newHash);
    }

    // Local files to which something comes between the look into an emptied folder and its removal.
    private sealed class FilledLate(ILocalFiles files, Func<PairDef, string, LocalFacts, CancellationToken, Task> recycle) : TestDoubles.PortableNames(files), ILocalFiles
    {
        Task ILocalFiles.RecycleEmptied(PairDef pair, string path, LocalFacts expected, CancellationToken ct) => recycle(pair, path, expected, ct);
    }

    // An emptied folder goes to the bin only while it is empty: a file that arrives after the look keeps the folder, and both stay at their place.
    private static async Task FilledAfterTheLook(Db db, PairDef pair)
    {
        const string name = "filled-late";
        var full = Path.Combine(pair.LocalRoot, name); var late = Path.Combine(full, "late.txt");
        using var pc = new Convergence.PcUser(); var device = pc.Files;
        var id = OnPc(pair, name, true).FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var cloud = new Pages();
        var filled = new FilledLate(device, (p, path, expected, ct) => { File.WriteAllText(late, "late"); return device.RecycleEmptied(p, path, expected, ct); });
        var left = await Engine(db, pair, cloud, cloud, filled).RemoveAsync(new(name, Side.Local, id), false, () => true, default);
        Check.Require(left == 1 && File.ReadAllText(late) == "late" && SyncShark.Core.LocalFeed.LocalStat.Read(full)!.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture) == id,
            $"A folder filled after the look was removed with its new file or counted as removed: left {left}");
        File.Delete(late);
        left = await Engine(db, pair, cloud, cloud, device).RemoveAsync(new(name, Side.Local, id), false, () => true, default);
        Check.Require(left == 0 && !Directory.Exists(full) && Directory.EnumerateDirectories(pc.OwnBin).Count(entry => Directory.Exists(Path.Combine(entry, name))) == 1, $"An emptied folder did not go to the bin: left {left}");
    }

    private static readonly WriteResult Busy = new(Outcome.Transient, null, nameof(TextKey.WaitTooManyRequests), TimeSpan.FromSeconds(1));

    // The pass ended as a failed one, so the removal is taken up again.
    private static async Task<bool> Unfinished(Task<int?> pass)
    {
        try { await pass; return false; } catch (IOException e) when (e.Message == Text.Get(TextKey.WaitItemRetry)) { return true; }
    }

    // Each Dropbox delete is asked once more when its wait is over: the folder must still be at the confirmed place and the removal still wanted.
    private static async Task AskedAfterWaiting(Db db, PairDef pair)
    {
        var folder = new RemoteFacts(true, "fid", null, null, 0, 0); var inner = folder with { Id = "did" };
        var file = new RemoteFacts(false, "cid", "rev", "h", 1, 1);
        var facts = new Dictionary<string, RemoteFacts> { ["W"] = folder, ["W/d"] = inner, ["W/c.txt"] = file };
        foreach (var (name, remote) in facts) await Synced(db, pair, name, OnPc(pair, name, remote.IsFolder), remote);
        RemoteFacts? AtPlace(string path) => facts.GetValueOrDefault(PathNames.NormalizeRelative(path.TrimStart('/')));
        foreach (var oneStep in new[] { true, false })
        {
            var deletes = oneStep ? 1 : facts.Count;
            var wanted = true;
            Pages pages = null!;
            Task<int?> Remove(Action<int> whileWaiting)
            {
                wanted = true;
                pages = new Pages(new RemotePage([], "c", false)) { Seen = AtPlace, WhileWaiting = whileWaiting };
                var actor = Engine(db, pair, pages, pages);
                return actor.RemoveAsync(new("W", Side.Remote, "fid"), oneStep, () => wanted, default);
            }
            // The root waits last. In one step the later item pass finds the place empty; item by item the folder counts as left.
            Check.Require(await Remove(nth => { if (nth == deletes) pages.Seen = address => address == folder.Id ? folder : null; }) == (oneStep ? 0 : 1) && pages.Deletes.Count == deletes - 1,
                $"A folder moved while its delete waited was deleted at its new place: one step {oneStep}");
            for (int cancelled = 1; cancelled <= deletes; cancelled++)
                Check.Require(await Remove(nth => { if (nth == cancelled) wanted = false; }) == null && pages.Deletes.Count == cancelled - 1,
                    $"A removal cancelled while delete {cancelled} waited still ran or was counted as left: one step {oneStep}");
            // A place that cannot be read ends the pass with the read's own failure, so nothing counts as left.
            bool unread = false; var slowed = new RefusedReadException("unread", null, null, Busy);
            try { await Remove(nth => { if (nth == deletes) pages.Seen = _ => throw slowed; }); }
            catch (HttpRequestException e) when (e == slowed) { unread = true; }
            Check.Require(unread && pages.Deletes.Count == deletes - 1, $"A folder whose place could not be read was deleted or counted as left: one step {oneStep}");
            // No connection before the question: that is no answer about the folder, so the pass ends unfinished.
            Check.Require(await Unfinished(Remove(nth => pages.Offline = nth >= deletes)) && pages.Deletes.Count == deletes - 1, $"A delete that got no connection ended the removal: one step {oneStep}");
            Check.Require(await Remove(_ => { }) == 0 && pages.Deletes.Count == deletes, $"A confirmed removal did not finish: one step {oneStep}");
        }
    }

    // The whole pass is told as one removal of the folder, however many items go one by one, and it ends with the pass: also one that is cancelled or fails.
    private static async Task ToldAsOneRemoval(Db db, PairDef pair)
    {
        var folder = new RemoteFacts(true, "tid", null, null, 0, 0);
        var facts = new Dictionary<string, RemoteFacts> { ["T"] = folder };
        foreach (var name in new[] { "a", "b", "c" }) facts["T/" + name + ".txt"] = new(false, "t-" + name, "rev", "h", 1, 1);
        foreach (var (name, remote) in facts) await Synced(db, pair, name, OnPc(pair, name, remote.IsFolder), remote);
        var told = new PairActivityInfo(PairActivityKind.Delete, WriteSide: Side.Remote, WritePath: "T") { IsFolder = true, Reason = "Folder selection changed" };
        var wrong = new List<string>();
        foreach (var oneStep in new[] { true, false }) foreach (var end in new[] { "done", "cancelled", "failed" })
        {
            var wanted = true;
            var wakes = 0;
            var slot = new PairActivitySlot(() => wakes++) { Phase = new(PairActivityKind.Idle) };
            wakes = 0;
            var during = new List<PairActivityInfo?>();
            var pages = new Pages(new RemotePage([], "c", false)) { Seen = path => facts.GetValueOrDefault(path.TrimStart('/')), Offline = end == "failed" };
            pages.WhileWaiting = _ =>
            {
                during.Add(slot.Read());
                wanted = end != "cancelled";
            };
            PairActivitySlot.Current.Value = slot;
            try { await Unfinished(Engine(db, pair, pages, pages).RemoveAsync(new("T", Side.Remote, "tid"), oneStep, () => wanted, default)); }
            finally { PairActivitySlot.Current.Value = null; }
            if (during.Count == 0 || during.Any(shown => shown != told) || wakes != 2 || slot.Read()?.Kind != PairActivityKind.Idle)
                wrong.Add($"{end}, one step {oneStep}: {wakes} wakes, then {slot.Read()?.Kind}; shown {string.Join(" | ", during.Distinct())}");
        }
        Check.Require(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    // What happens in Dropbox while a file's confirmed removal waits: it takes the file only at the place and in the version it was confirmed in.
    private static async Task ChangedWhileWaiting(Db db, PairDef pair)
    {
        foreach (var change in new[] { "none", "moved", "parent-moved", "replaced" })
        {
            var cloud = new FakeDropbox(TimeProvider.System);
            var path = change + "/f.txt";
            var folder = cloud.User.CreateFolder("/" + change); var file = cloud.User.Create("/" + path, [1]);
            foreach (var (name, facts) in new[] { (change, folder), (path, file) }) await Synced(db, pair, name, OnPc(pair, name, facts.IsFolder), facts);
            var waited = false;
            var writer = new ActorChecks.Provider { Delete = async item => {
                if (!waited)
                {
                    waited = true;
                    if (change == "moved") cloud.User.Move("/" + path, "/" + change + "/away.txt");
                    if (change == "parent-moved") cloud.User.Move("/" + change, "/" + change + "-away");
                    if (change == "replaced") { cloud.User.Delete("/" + path); file = cloud.User.Create("/" + path, [2]); }
                }
                return (await cloud.DeleteAsync([item], default)).Single();
            } };
            var actor = Engine(db, pair, cloud, writer);
            var left = await actor.RemoveAsync(new(path, Side.Remote, file.Id, file.Rev), false, () => true, default);
            var now = (await cloud.ReadOneAsync(file.Id, default)).Facts;
            // A move gives the file a new revision and leaves the rest of it as it was.
            var moved = change is "moved" or "parent-moved";
            var kept = now != null && now == file with { Rev = now.Rev } && (now.Rev != file.Rev) == moved;
            Check.Require(waited && (change == "none" ? left == 0 && now == null : left == 1 && kept), $"A removal did not follow what it was confirmed for: {change}, left {left}, file {now?.Rev}");
        }
    }

    // A child added in Dropbox while the folder's delete waits keeps the folder and itself. One step sees it once the feed has recorded it.
    private static async Task FilledWhileWaiting(Db db, PairDef pair)
    {
        foreach (var oneStep in new[] { true, false })
        {
            var name = "filled-" + oneStep; var cloud = new FakeDropbox(TimeProvider.System);
            var folder = cloud.User.CreateFolder("/" + name); RemoteFacts? child = null;
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, folder)], null, default);
            await db.Base.RecordAsync(pair.Id, [new(db.Pairs.Find(pair.Id, PathNames.Key(name))!, RecordKind.Synced, null, folder, null, null, 0, Again: true)], default);
            var writer = new ActorChecks.Provider { Delete = async item => {
                if (child == null)
                {
                    child = cloud.User.Create("/" + name + "/new.txt", [1]);
                    if (oneStep) await db.Observed.ApplyRemoteAsync(pair.Id, [new(name + "/new.txt", child)], null, default);
                }
                return (await cloud.DeleteAsync([item], default)).Single();
            } };
            var actor = Engine(db, pair, cloud, writer);
            var left = await actor.RemoveAsync(new(name, Side.Remote, folder.Id), oneStep, () => true, default);
            Check.Require(child != null && left == 1 && (await cloud.ReadOneAsync(folder.Id, default)).Facts != null && (await cloud.ReadOneAsync(child.Id, default)).Facts == child,
                $"A child added while the folder's delete waited went with it: one step {oneStep}, left {left}");
        }
    }

    // After a lost reply only the folder's identity tells whether the delete took effect: its path says the opposite in both cases.
    private static async Task LostFolderReply(Db db, PairDef pair)
    {
        foreach (var gone in new[] { true, false })
        {
            var cloud = new FakeDropbox(TimeProvider.System);
            cloud.User.CreateFolder("/L");
            var id = (await cloud.ReadOneAsync("/L", default)).Facts!.Id;
            var writer = new ActorChecks.Provider { Delete = async item => {
                if (await FakeDropbox.Stopped(item, default) is { } stopped) return stopped;
                if (gone) { cloud.User.Delete("/L"); cloud.User.CreateFolder("/L"); } else cloud.User.Move("/L", "/L-away");
                return new(Outcome.Lost, null, nameof(TextKey.FailDropboxOutcomeUnknown), null);
            } };
            var actor = Engine(db, pair, cloud, writer);
            int? left = null;
            try { left = await actor.RemoveAsync(new("L", Side.Remote, id), false, () => true, default); }
            catch (ItemFailedException e) when (e.Cause == TextKey.FailDropboxOutcomeUnknown) { }
            Check.Require(left == (gone ? 0 : (int?)null) && ((await cloud.ReadOneAsync(id, default)).Facts == null) == gone,
                $"A lost folder delete was settled without reading its identity: gone {gone}");
        }
    }

    // Neither a "busy" answer to the delete nor a refused look before it is an answer about the item, so the removal stays pending.
    private static async Task BusyAndUnread(Db db, PairDef pair)
    {
        async Task<(bool Waits, int Sent, bool Refused)> Remove(Func<string, IAsyncEnumerable<RemotePage>> children)
        {
            int sent = 0;
            var cloud = new ActorChecks.Provider { Seen = _ => new RemoteFacts(true, "fid", null, null, 0, 0), Children = children };
            cloud.Delete = async item => { if (await FakeDropbox.Stopped(item, default) is { } stopped) return stopped; sent++; return Busy; };
            var actor = Engine(db, pair, cloud, cloud);
            try { return (await Unfinished(actor.RemoveAsync(new("G", Side.Remote, "fid"), false, () => true, default)), sent, false); }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Forbidden) { return (false, sent, true); }
        }
        Check.Require(await Remove(_ => new Pages(new RemotePage([], "c", false)).ChildrenAsync("", default)) == (true, 1, false), "A busy answer to a removal's delete ended the removal");
        var refusal = new RefusedReadException("refused", null, System.Net.HttpStatusCode.Forbidden, new(Outcome.Permanent, null, nameof(TextKey.DropboxRefused), null));
        Check.Require(await Remove(_ => throw refusal) == (false, 0, true), "A refused listing ended the removal or counted the folder as left");
    }

    // Items that still are what was recorded go, an emptied folder last; a changed and a never synced item stay, and with them the folder.
    private static async Task ItemByItem(Db db, PairDef pair)
    {
        string Full(string p) => Path.Combine(pair.LocalRoot, p);
        Directory.CreateDirectory(Full("F/S"));
        foreach (var name in new[] { "F/a.txt", "F/b.txt", "F/S/d.txt", "Other/a.txt" }) { Directory.CreateDirectory(Path.GetDirectoryName(Full(name))!); File.WriteAllText(Full(name), name); }
        // Recorded and clean at the Save commit: F, F/S and three files; a sibling rule's identical old rows are never touched.
        await Mirrored(db, pair, false, "F", "F/S", "F/a.txt", "F/b.txt", "F/S/d.txt", "Other", "Other/a.txt");
        File.WriteAllText(Full("F/b.txt"), "changed after the Save");
        File.WriteAllText(Full("F/new.txt"), "never synced");
        var confirmed = Confirmed(db, pair, "F", Side.Local);
        var mirror = Mirror(); var actor = Engine(db, pair, mirror, mirror);
        Check.Require(await actor.RemoveAsync(confirmed, false, () => false, default) == null && File.Exists(Full("F/a.txt")), "A removal whose entry a later Save deleted must stop before any item");
        var left = await actor.RemoveAsync(confirmed, false, () => true, default);
        Check.Require(!File.Exists(Full("F/a.txt")) && !File.Exists(Full("F/S/d.txt")) && !Directory.Exists(Full("F/S")), "Pinned items matching their saved version are removed, an emptied folder last");
        Check.Require(File.Exists(Full("F/b.txt")) && File.Exists(Full("F/new.txt")) && Directory.Exists(Full("F")) && left == 2, $"Changed and never-synced items stay, so the root stays: left {left}");
        Check.Require(await db.Observed.RecoveryAsync("r-F/a.txt", "h", "", default) == null, "Indexed an exclusion removal");
        Check.Require(File.Exists(Full("Other/a.txt")), "A sibling with identical old rows is never touched");
        File.Delete(Full("F/b.txt")); File.Delete(Full("F/new.txt"));
        var replaced = await actor.RemoveAsync(new("F", Side.Local, "999"), false, () => true, default);
        Check.Require(replaced == 1 && Directory.Exists(Full("F")), $"A replacement root folder is never removed: left {replaced}");
        Check.Require(await actor.RemoveAsync(confirmed, false, () => true, default) == 0 && !Directory.Exists(Full("F")), "The confirmed root goes once a complete look finds it empty");
    }

    // The fast path removes a clean folder that both sides hold, ignored content included, but only while the removal is still confirmed.
    private static async Task CleanFolderGoesWhole(Db db, PairDef pair)
    {
        string Full(string p) => Path.Combine(pair.LocalRoot, p);
        Directory.CreateDirectory(Full("H")); File.WriteAllText(Full("H/a.txt"), "a"); File.WriteAllText(Full("H/~$lock"), "ignored");
        await db.Pairs.SetRulesAsync(pair.Id, r => r with { Ignores = IgnoreRule.Defaults }, default); pair = db.Pairs.Find(pair.Id)!;
        await Mirrored(db, pair, true, "H", "H/a.txt");
        // Without the rule this file is a new one, and the folder is not removed whole.
        await db.Observed.ApplyLocalAsync(pair.Id, [new("H/~$lock", SyncShark.Core.LocalFeed.LocalStat.Read(Full("H/~$lock")))], null, default);
        var confirmed = Confirmed(db, pair, "H", Side.Local); int asks = 0;
        var mirror = Mirror(); var actor = Engine(db, pair, mirror, mirror);
        Check.Require(await actor.RemoveAsync(confirmed, true, () => ++asks < 2, default) == null && File.Exists(Full("H/~$lock")),
            "A removal cancelled during the fast path still ran");
        Check.Require(await actor.RemoveAsync(confirmed, true, () => true, default) == 0 && !Directory.Exists(Full("H")),
            "A confirmed removal of a clean two-sided folder did not take it whole, ignored content included");
    }

    // A bin in other storage takes each file by itself, so the look whether the folder may go whole ends at its first file, however many follow.
    private static async Task FirstFileEndsTheLook(Db db, PairDef pair)
    {
        var rows = new List<int>();
        foreach (var files in new[] { 4, 8 })
        {
            var name = "apart-" + files; string Full(string p) => Path.Combine(pair.LocalRoot, p);
            string[] inside = [.. Enumerable.Range(0, files).Select(n => $"{name}/{n}.txt")];
            Directory.CreateDirectory(Full(name)); foreach (var file in inside) File.WriteAllText(Full(file), file);
            await Mirrored(db, pair, true, [name, .. inside]);
            var observed = System.Reflection.DispatchProxy.Create<IObservedStore, DeletionReadChecks.CountedRows>();
            var counted = (DeletionReadChecks.CountedRows)(object)observed; counted.Inner = db.Observed;
            var mirror = Mirror(); var actor = Engine(db, pair, mirror, mirror, new TestDoubles.BinInOtherStorage(Convergence.PcUser.Device()), observed: observed);
            var left = await actor.RemoveAsync(Confirmed(db, pair, name, Side.Local), true, () => true, default);
            Check.Require(left == 0 && !Directory.Exists(Full(name)), $"The folder of {files} files did not go item by item: left {left}");
            rows.Add(counted.Rows);
        }
        Check.Require(rows[0] == rows[1], $"The look read {rows[0]} rows of a folder with 4 files and {rows[1]} of one with 8");
    }

    // A folder with no record (something reappeared after the first removal) is not removed whole; it stays with the notice.
    private static async Task ReappearedFolder(Db db, PairDef pair)
    {
        string Full(string p) => Path.Combine(pair.LocalRoot, p);
        Directory.CreateDirectory(Full("J")); File.WriteAllText(Full("J/new.txt"), "new");
        await db.Observed.ApplyLocalAsync(pair.Id, [new("J", SyncShark.Core.LocalFeed.LocalStat.Read(Full("J")))], null, default);
        var mirror = Mirror();
        Check.Require(await Engine(db, pair, mirror, mirror).RemoveAsync(Confirmed(db, pair, "J", Side.Local), true, () => true, default) == 1 && File.Exists(Full("J/new.txt")), "A reappeared folder was removed whole");
    }

    // An unreadable item is never counted as already removed, even where the platform's own existence probe says no.
    private static async Task UnreadableItem(Db db, PairDef pair)
    {
        string Full(string p) => Path.Combine(pair.LocalRoot, p);
        Directory.CreateDirectory(Full("K")); File.WriteAllText(Full("K/a.txt"), "a");
        await Mirrored(db, pair, false, "K", "K/a.txt");
        Directory.Delete(Full("K"), true); // Hidden from the probe, as an inaccessible folder is on a platform without access.
        var failures = new List<string>(); var mirror = Mirror();
        var denied = Engine(db, pair, mirror, mirror, new Denied(Convergence.PcUser.Device()), new Loop.RepairChecks.Log(failures.Add));
        var unread = await denied.RemoveAsync(Confirmed(db, pair, "K", Side.Local), false, () => true, default);
        Check.Require(unread == 2, $"An item the local files could not read was counted as removed: left {unread}");
        Check.Require(failures.SequenceEqual(new[] { "K/a.txt", "K" }.Select(path =>
            LogLine.Of("Failed", "RemoveAsync", path, "UnauthorizedAccessException: " + path, "Transient"))), "Missing removal error or wrong item");
    }

    // The look at a folder that is to go whole is refused: the pair's session goes on and takes it item by item. A folder that stays unreadable keeps its place with the notice.
    private static Task FolderLookRefused(bool always) => Loop.PairLoopChecks.WithClock(async (clock, _, pair, cloud, db) =>
    {
        const string name = "refused";
        string[] files = [name + "/a.txt", name + "/b.txt"];
        await Synced(db, pair, name, OnPc(pair, name, true), cloud.User.CreateFolder(pair.RemoteRoot + "/" + name));
        foreach (var file in files) await Synced(db, pair, file, OnPc(pair, file, false), cloud.User.Create(pair.RemoteRoot + "/" + file, [1]));
        var failed = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new Loop.RepairChecks.Log(line =>
        {
            if (line.StartsWith("Wait\tPairLoop\t", StringComparison.Ordinal)) failed.Enqueue(line);
        });
        await using var volume = new Loop.PairLoopChecks.JournalFree(new SyncShark.Core.LocalFeed.VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false };
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var unread = new FolderUnread(Convergence.PcUser.Device(), name, always ? int.MaxValue : 1);
        var loop = new SyncShark.Core.Loop.PairLoop(pair, db, volume, unread, _ => new((cloud, cloud)), SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        try
        {
            await Loop.PairLoopChecks.Comes(loop, clock, stop, running, "the pair was idle", () => loop.Status.Phase == PairPhase.Idle);
            var rules = db.Pairs.Find(pair.Id)!.Rules.KeepOneSide(name, Kept.Remote, db.Pairs.Find(pair.Id, PathNames.Key(name))).Rules;
            clock.AdvanceSave();
            await db.Pairs.SetRulesAsync(pair.Id, _ => rules, default);
            loop.RulesSaved(rules, rules.Removals);
            await Loop.PairLoopChecks.Comes(loop, clock, stop, running, "the removal ended", () => db.Pairs.Find(pair.Id)!.Rules.Removals.Count == 0);
        }
        finally { await Loop.RepairChecks.Stopped(running, stop); }
        var notice = db.Pairs.Find(pair.Id, PathNames.Key(name))?.LastError;
        Check.Require(failed.IsEmpty, "The refused look ended the session: " + string.Join(" | ", failed));
        Check.Require(!files.Any(file => File.Exists(Path.Combine(pair.LocalRoot, file))) && Directory.Exists(Path.Combine(pair.LocalRoot, name)) == always &&
            notice == (always ? nameof(TextKey.FailRemovalLeftItems) : null), $"Refused for good {always}: the notice is {notice ?? "none"}");
        foreach (var file in files) Check.Require((await cloud.ReadOneAsync(pair.RemoteRoot + "/" + file, default)).Facts != null, "Dropbox lost " + file);
    });

    // The pair's folder goes away at the look at a folder that is to go whole, or at the second file of one that goes item by item. The removal
    // waits without a notice, what had gone stays gone, and the rest goes once the pair's folder is back.
    private static Task RootGoesAway(bool whole) => Loop.PairLoopChecks.WithClock(async (clock, _, pair, cloud, db) =>
    {
        const string name = "leaving";
        var folder = Path.Combine(pair.LocalRoot, name);
        await Synced(db, pair, name, OnPc(pair, name, true), cloud.User.CreateFolder($"{pair.RemoteRoot}/{name}"));
        foreach (var file in new[] { "/1.txt", "/2.txt" })
            await Synced(db, pair, name + file, OnPc(pair, name + file, false), cloud.User.Create($"{pair.RemoteRoot}/{name}{file}", [1]));
        var walker = new SyncShark.Core.LocalFeed.VolumeFeed(pair.LocalRoot, db.Observed, new Sink());
        await using var volume = new Loop.PairLoopChecks.JournalFree(walker, db.Observed, _ => { }) { WalksEveryStart = false };
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        var awayAt = whole ? 1 : 2;
        var files = new RootAway(Convergence.PcUser.Device(), awayAt);
        var loop = new SyncShark.Core.Loop.PairLoop(pair, db, volume, files, _ => new((cloud, cloud)), SettingsParser.Load(), new Sink(), clock);
        PairDef Saved() => db.Pairs.Find(pair.Id)!;
        string? Notice() => db.Pairs.Find(pair.Id, PathNames.Key(name))?.LastError;
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        Task Until(string awaited, Func<bool> done) => Loop.PairLoopChecks.Comes(loop, clock, stop, running, awaited, done);
        try
        {
            await Until("the pair was idle", () => loop.Status.Phase == PairPhase.Idle);
            clock.AdvanceSave();
            var rules = Saved().Rules.KeepOneSide(name, Kept.Remote, db.Pairs.Find(pair.Id, PathNames.Key(name))).Rules;
            await db.Pairs.SetRulesAsync(pair.Id, _ => rules, default);
            loop.RulesSaved(rules, whole ? rules.Removals : null);
            await Until("the loss was told", () => Saved() is var now && (now.LastError == nameof(TextKey.LocalRootMissing) || now.Rules.Removals.Count == 0));
            var there = Directory.GetFiles(folder).Length;
            Check.Require(files.Away && Saved().Rules.Removals.Count == 1 && Notice() == null && there == (whole ? 2 : 1),
                $"Whole {whole}: while the pair's folder was away {Saved().Rules.Removals.Count} removals waited, {there} files stood, the notice was {Notice() ?? "none"}");
            Check.Require(files.looks == awayAt, $"Whole {whole}: the removal looked {files.looks} times while the folder was away; it went away at look {awayAt}");
            files.Away = false;
            await Until("the removal ended", () => Saved().Rules.Removals.Count == 0);
        }
        finally { await Loop.RepairChecks.Stopped(running, stop); }
        Check.Require(!Directory.Exists(folder) && Notice() == null && volume.Walks == 0,
            $"Whole {whole}: the folder stayed {Directory.Exists(folder)}, the notice is {Notice() ?? "none"}, {volume.Walks} scans ran");
        Check.Require(cloud.Snapshot($"{pair.RemoteRoot}/{name}").Entries.Count(entry => !entry.Facts!.IsFolder) == 2, "Dropbox lost a file");
    });

    // Dropbox: a first page that is empty but has more entries is not empty.
    private static async Task ListedToTheEnd(Db db, PairDef pair)
    {
        PendingRemoval confirmed = new("G", Side.Remote, "fid");
        var more = new Pages(new RemotePage([], "c1", true), new RemotePage([new("/Pair/F/x", new RemoteFacts(false, "x", "r", "h", 1, 1))], "c2", false));
        Check.Require(await Engine(db, pair, more, more).RemoveAsync(confirmed, false, () => true, default) == 1 && more.Deletes.Count == 0, "A first empty page with more to come is not an empty folder");
        var empty = new Pages(new RemotePage([], "c1", true), new RemotePage([], "c2", false));
        var run = new List<string>(); var app = new List<string>();
        var actor = Engine(db, pair, empty, empty, log: new Loop.RepairChecks.Log(run.Add), appLog: new Loop.RepairChecks.Log(app.Add));
        Check.Require(await actor.RemoveAsync(confirmed, false, () => true, default) == 0 && empty.Deletes.Single().ParentRev == null, "Every page empty: the folder is deleted");
        Check.Require(run.Count == 0 && app.SequenceEqual([LogLine.Of("Issue", "RemoveAsync", "G", pair.Id, "DeleteAsync")]), "Successful removal must appear only in process diagnostics");
    }

    public static Task Run()
    {
        // Each check has a pair and a store of its own.
        static Check On(Func<Db, PairDef, Task> check) => new(check.Method.Name, () => ActorChecks.WithPair((pair, _, db, _, _, _) => check(db, pair)));
        return Check.All(On(CancelledRecycle), On(ReplacedRoot), On(ItemByItem), On(CleanFolderGoesWhole), On(FirstFileEndsTheLook), On(ReappearedFolder), On(UnreadableItem), On(ListedToTheEnd),
            On(KeptSideDecides), On(OneStepBesideKept), On(WholeIsRefused), On(AskedAfterWaiting), On(ToldAsOneRemoval), On(ChangedWhileWaiting), On(FilledWhileWaiting), On(FilledAfterTheLook), On(LostFolderReply), On(BusyAndUnread),
            new("The look at the folder is refused once", () => FolderLookRefused(false)), new("The look at the folder is refused for good", () => FolderLookRefused(true)),
            new("The pair's folder goes away at the look at the folder", () => RootGoesAway(true)), new("The pair's folder goes away at the second file", () => RootGoesAway(false)));
    }
}
