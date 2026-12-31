using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;
namespace SyncShark.Core.Tests.Act;
/// <summary>Download stages, exports and replacements never leave an incomplete file, a stage the bin cannot take stays in place, the drive images folder is only compared,
/// and a file whose folder was left out while it waited for its download is not placed.</summary>
internal static class DownloadStageChecks
{
    public static async Task Run()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(pc.Root);
        var temporary = StageNames.For(pair);
        using (var held = new DownloadStage(temporary, FileAccess.ReadWrite)) {
            held.File.WriteByte(73);
            held.File.Position = 0;
            Check.Require(held.File.ReadByte() == 73, "Hydration stage cannot be read back");
            try
            {
                using var duplicate = new DownloadStage(temporary, FileAccess.Write);
                throw new InvalidDataException("Reopened a stage");
            }
            catch (IOException) { }
        }
        Check.Require(!File.Exists(temporary), "An unpublished stage survived disposal");
        var export = StageNames.ForExport(pc.Root);
        Check.Require(StageNames.IsStage(Path.GetFileName(export)) && !StageNames.IsStage(Path.GetFileName(export),pair.Id), "Export stage belongs to a pair sweep");
        var original=Path.Combine(pc.Root,"Document.txt");
        File.WriteAllText(original,"keep");
        var saved=await SelectedFiles.Export(pc.Root,"Document.txt",file=>file.WriteAsync(new byte[]{73}).AsTask(),default);
        Check.Require(File.ReadAllText(original)=="keep" && Path.GetFileName(saved)=="Document (2).txt" && File.ReadAllBytes(saved).Single()==73,"Export replaced or misreported a file");
        using(var stop=new CancellationTokenSource()){
            try
            {
                await SelectedFiles.Export(pc.Root,"Cancelled",file=>
                {
                    file.WriteByte(1);
                    stop.Cancel();
                    return Task.CompletedTask;
                },stop.Token);
                throw new InvalidOperationException("Cancelled export published");
            }
            catch(OperationCanceledException){} Check.Require(!File.Exists(Path.Combine(pc.Root,"Cancelled")) && !Directory.EnumerateFiles(pc.Root).Any(f=>StageNames.IsStage(Path.GetFileName(f))),"Cancelled export leaked a stage or a final file");
        }
        var stage = StageNames.For(pair);
        File.WriteAllText(stage, "fixture");
        var bin = new NoRoomBin(PcUser.Device());
        var logged = new List<string>();
        await StageSweep.RecycleAsync(bin, pair, default, new Loop.RepairChecks.Log(logged.Add));
        Check.Require(logged.Single()==LogLine.Of("Issue",nameof(StageSweep.RecycleAsync),Path.GetFileName(stage),pair.Id,nameof(InsufficientSpaceException)),"Stage refusal lost its typed result");
        Check.Require(bin.Recycled.Count == 1 && bin.Recycled[0] == Path.GetFileName(stage), "The full bin was not offered exactly the pair's stage");
        Check.Require(File.Exists(stage) && File.ReadAllText(stage) == "fixture", "A full device lost the stage");
        await LeftOutWhileQueued();
        await StoppedReplacement();
        ImagesFolderOnlyCompared();
    }

    /// <summary>A taken name gets the next number; any other failure, and a cancel, end the search. Without that a download into a folder that is gone
    /// would try names for ever.</summary>
    internal static Task NumberedNames()
    {
        var tried = new List<string>();
        string Search(string name, Func<bool> publish, CancellationToken ct = default)
        {
            tried.Clear();
            return StageNames.PublishFree(name, leaf =>
            {
                tried.Add(leaf);
                Check.Require(tried.Count <= 3, "The search went on: " + string.Join(", ", tried));
                return publish();
            }, ct);
        }
        Check.Require(Search("Pack.tar.gz", () => tried.Count == 3) == "Pack.tar (3).gz" && tried.SequenceEqual(["Pack.tar.gz", "Pack.tar (2).gz", "Pack.tar (3).gz"]),
            "Wrong numbered names: " + string.Join(", ", tried));
        var gone = new DirectoryNotFoundException();
        try
        {
            Search("Document.txt", () => throw gone);
            throw new InvalidDataException("A folder that is gone passed for a taken name");
        }
        catch (DirectoryNotFoundException e) when (e == gone) { }
        Check.Require(tried.Count == 1, "Another name was tried after an error");
        using var stop = new CancellationTokenSource();
        try
        {
            Search("Document.txt", () => { stop.Cancel(); return false; }, stop.Token);
            throw new InvalidDataException("A cancelled search published");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check.Require(tried.Count == 1, "Another name was tried after a cancel");
        return Task.CompletedTask;
    }

    /// <summary>A download by hand never gets the name of a download stage, because the sweep of a pair could take the file.</summary>
    internal static async Task ReservedNames()
    {
        using var pc = new PcUser();
        ISelectedFiles files = PcUser.Device();
        var filled = false;
        try
        {
            await files.Export(pc.Root, Path.GetFileName(StageNames.ForExport(pc.Root)), _ => { filled = true; return Task.CompletedTask; }, default);
            throw new InvalidDataException("A download got the name of a stage");
        }
        catch (ArgumentException) { }
        Check.Require(!filled, "A refused name was only refused after the download");
    }

    // Checking a pair folder against the drive images folder creates nothing, and still refuses a pair that would hold it.
    private static void ImagesFolderOnlyCompared()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var parent = dir.CreateSubdirectory("parent").FullName;
            var images = Path.Combine(parent, "product", "images");
            var beside = dir.CreateSubdirectory("pair").FullName;
            DriveImages.ValidatePair(beside, images);
            Refused(parent);
            Refused(dir.FullName);
            Check.Require(!Directory.EnumerateFileSystemEntries(parent).Any(), "Checking a pair folder created the images folder");
            // Once the folder is there, neither it nor a folder in it can be a pair folder.
            var inside = Directory.CreateDirectory(Path.Combine(images, "run")).FullName;
            DriveImages.ValidatePair(beside, images);
            foreach (var overlap in new[] { parent, images, inside }) Refused(overlap);

            void Refused(string pair)
            {
                try { DriveImages.ValidatePair(pair, images); }
                catch (ItemFailedException e) when (e.Cause == TextKey.DriveImagesInsidePair) { return; }
                throw new InvalidDataException("A pair folder that overlaps the images folder was accepted");
            }
        }
        finally { dir.Delete(true); }
    }

    /// <summary>The account with a queue for downloads: before the file of the folder Leaves gets its turn, something else happens.</summary>
    private sealed class Queue(FakeDropbox account, Action beforeTurn) : Loop.PairLoopChecks.Reader(account)
    {
        internal Stream? Opened;
        public override async Task<Stream> DownloadAsync(string path, string rev, CancellationToken ct)
        {
            if (!path.Contains("Leaves", StringComparison.Ordinal)) return await base.DownloadAsync(path, rev, ct);
            beforeTurn();
            return Opened = await base.DownloadAsync(path, rev, ct);
        }
    }

    // Two files come down in one group, and the folder of the first one is set to Not synced while that file waits in the reader.
    private static async Task LeftOutWhileQueued()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(pc.Root);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var cloud = new FakeDropbox(TimeProvider.System);
        var rules = pair;
        byte[] content = [7, 7];
        string[] paths = ["Leaves/first.txt", "Stays/second.txt"];
        foreach (var path in paths)
        {
            var folder = PathNames.Parent(path);
            Directory.CreateDirectory(pc.At(folder));
            var remoteFolder = cloud.User.CreateFolder(PathNames.RootedDropboxPath(pair.RemoteRoot, folder));
            var remote = cloud.User.Create(PathNames.RootedDropboxPath(pair.RemoteRoot, path), content);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(folder, LocalStat.Read(pc.At(folder)))], null, default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(folder, remoteFolder), new(path, remote)], null, default);
        }
        var queue = new Queue(cloud, () => rules = pair with { Rules = pair.Rules with { Exclusions = [new("Leaves")] } });
        var actor = new Actor(pair, () => new(rules, DriveType.Fixed), db.Observed, db.Base, PcUser.Device(), queue, cloud,
            SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
        ItemRow Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path))!;
        await actor.RunAsync([.. paths.Select(path => new Step(Op.Download, Row(path)))], true, default);
        Check.Require(queue.Opened is { CanRead: false }, "The waiting download was not opened, or what was opened was not closed");
        Check.Require(!File.Exists(pc.At(paths[0])) && Row(paths[0]) is { Base: null, LastError: null }, "A file of a left-out folder was placed, or is reported");
        Check.Require(File.Exists(pc.At(paths[1])) && File.ReadAllBytes(pc.At(paths[1])).SequenceEqual(content) && Row(paths[1]).Base != null,
            "The other download of the group did not arrive or was not recorded");
    }

    // A changed version whose installation stops half way must never leave a cut-off file under the user's name.
    private static async Task StoppedReplacement()
    {
        var dir = Directory.CreateTempSubdirectory();
        var pair = LocalWalkChecks.Pair(dir.FullName) with { Id = Guid.NewGuid().ToString("N") };
        try
        {
            await using var db = await Db.OpenAsync(Path.Combine(dir.FullName, "fixture.db"), default);
            await db.Pairs.AddAsync(pair, default);
            var provider = new ActorChecks.Provider();
            var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base, PcUser.Device(), provider, provider,
                SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
            const string name = "kept";
            var full = Path.Combine(dir.FullName, name);
            // The new version needs several copy buffers; the reader below blocks writing only near its end.
            var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(4 * SettingsParser.Load().StreamCopyBufferBytes);
            var old = Version("old", bytes[..4]);
            var changed = Version("changed", bytes);
            CloudFiles.Register(pair);
            try
            {
                long connection = CloudFiles.CfConnectSyncRoot(dir.FullName, (request, path, version, at, length) =>
                    actor.FetchAsync(request, Path.GetRelativePath(dir.FullName, path), version, at, length, default).GetAwaiter().GetResult(), _ => { }, new Loop.RepairChecks.Log());
                try
                {
                    await Observe(old);
                    await Run(Op.PlaceOnline);
                    ExplorerMarks.Pin(pair, new(pair, DriveType.Fixed), name, true);
                    await Observe(changed);
                    using (var reader = new FileStream(LocalNative.Open(full, LocalNative.ReadData, FileShare.ReadWrite | FileShare.Delete), FileAccess.Read))
                    {
                        reader.Lock(bytes.Length - 1, 1);
                        await Run(Op.Download);
                    }
                    var after = LocalStat.Read(full);
                    Check.Require(after == null || LocalFacts.IsPointer(after) && after.Size == old.Size || !LocalFacts.IsPointer(after) && File.ReadAllBytes(full).SequenceEqual(bytes),
                        $"A stopped replacement left a cut-off file: {after}");
                    await Observe(changed);
                    if (Row().Base?.RemoteRev != changed.Rev) await Run(Op.Download);
                    Check.Require(File.ReadAllBytes(full).SequenceEqual(bytes) && Row().Base?.RemoteRev == changed.Rev &&
                        File.GetAttributes(full).HasFlag(LocalFacts.Pinned), "Keep did not finish with the changed version and its pin");
                }
                finally { CloudFiles.CfDisconnectSyncRoot(connection); }
            }
            finally { CloudFiles.Unregister(pair.Id); }

            RemoteFacts Version(string rev, byte[] body)
            {
                using var hash = provider.NewHash();
                hash.Append(body);
                provider.History.Add(rev, body);
                return new(false, "id", rev, hash.Finish(), body.Length, 1);
            }
            ItemRow Row() => db.Pairs.Find(pair.Id, PathNames.Key(name))!;
            Task Run(Op op) => actor.RunAsync([new(op, Row())], true, default, true);
            async Task Observe(RemoteFacts remote)
            {
                await db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(full))], null, default);
                await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], null, default);
            }
        }
        finally { dir.Delete(true); }
    }

    // The sweep reads the stage, asks whether it may move and offers it to the bin; nothing else is reached.
    private sealed class NoRoomBin(ILocalFiles files) : ILocalFiles
    {
        public readonly List<string> Recycled = [];
        public LocalFacts? Read(PairDef pair, string path) => files.Read(pair, path);
        public bool MayMoveStage(PairDef pair, string path) => true;
        public Task<(string Entry, string Path)?> Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null)
        {
            Recycled.Add(path);
            throw new InsufficientSpaceException(new IOException("full"));
        }
        public LocalSeen? ResolveFolder(PairDef pair, string path) => files.ResolveFolder(pair, path);
        public string LocalPath(string path) => throw new NotSupportedException();
        public void CheckName(string path) => throw new NotSupportedException();
        public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => throw new NotSupportedException();
        public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) => throw new NotSupportedException();
        public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => throw new NotSupportedException();
        public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => throw new NotSupportedException();
        public Task<(LocalFacts Facts, string? Kept)> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
            Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null, Action<long>? progress = null) => throw new NotSupportedException();
        public bool RootExists(string path) => files.RootExists(path);
        public (long Volume, string FileId, DriveType? Type) RootIdentity(string path) => throw new NotSupportedException();
        public Func<IEnumerable<string>, string?, IReadOnlySet<string>?, CancellationToken, Task<IReadOnlySet<string>>>? EmptyBin => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> BinFoldersAsync(IEnumerable<string> roots, CancellationToken ct) => throw new NotSupportedException();
        public Task<long> BinSizeAsync(IEnumerable<string> roots, string folder, CancellationToken ct) => throw new NotSupportedException();
        public Task<(LocalFacts Facts, string? Kept)?> TryRestore(PairDef pair, string path, RemoteFacts? source, LocalFacts? expected, (string Entry, string Path) copy, Func<IContentHash>? newHash, Func<Task<bool>> replacing, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, int days, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlySet<string>> LimitBinAsync(IEnumerable<string> pairRoots, long bytes, CancellationToken ct) => throw new NotSupportedException();
    }
}
