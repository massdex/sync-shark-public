using SyncShark.Core.Act;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.LocalFeed;
namespace SyncShark.Core.Tests.Act;
/// <summary>A device whose bin copy runs out of space leaves the stage in place instead of stopping the pair from starting.</summary>
internal static class StageSweepChecks
{
    public static async Task Run()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(pc.Root);
        var temporary = StageNames.For(pair);
        using (var held = new DownloadStage(temporary, FileAccess.ReadWrite)) {
            held.File.WriteByte(73); held.File.Position = 0;
            Check.Require(held.File.ReadByte() == 73, "Hydration stage cannot be read back");
            try { using var duplicate = new DownloadStage(temporary, FileAccess.Write); throw new InvalidDataException("Reopened a stage"); }
            catch (IOException) { }
        }
        Check.Require(!File.Exists(temporary), "An unpublished stage survived disposal");
        var export = StageNames.ForExport(pc.Root);
        Check.Require(StageNames.IsStage(Path.GetFileName(export)) && !StageNames.IsStage(Path.GetFileName(export),pair.Id), "Export stage belongs to a pair sweep");
        var original=Path.Combine(pc.Root,"Document.txt"); File.WriteAllText(original,"keep");
        var saved=await SelectedFiles.Export(pc.Root,"Document.txt",file=>file.WriteAsync(new byte[]{73}).AsTask(),default);
        Check.Require(File.ReadAllText(original)=="keep" && Path.GetFileName(saved)=="Document (2).txt" && File.ReadAllBytes(saved).Single()==73,"Export replaced or misreported a file");
        using(var stop=new CancellationTokenSource()){
            try{await SelectedFiles.Export(pc.Root,"Cancelled",file=>{file.WriteByte(1);stop.Cancel();return Task.CompletedTask;},stop.Token);throw new InvalidOperationException("Cancelled export published");}
            catch(OperationCanceledException){} Check.Require(!File.Exists(Path.Combine(pc.Root,"Cancelled")) && !Directory.EnumerateFiles(pc.Root).Any(f=>StageNames.IsStage(Path.GetFileName(f))),"Cancelled export leaked a stage or a final file");
        }
        var stage = StageNames.For(pair); File.WriteAllText(stage, "fixture");
        var bin = new NoRoomBin(PcUser.Device());
        var logged = new List<string>();
        await StageSweep.RecycleAsync(bin, pair, default, new Loop.RepairChecks.Log(logged.Add));
        Check.Require(logged.Single()==LogLine.Of("Issue",nameof(StageSweep.RecycleAsync),Path.GetFileName(stage),pair.Id,nameof(InsufficientSpaceException)),"Stage refusal lost its typed result");
        Check.Require(bin.Recycled.Count == 1 && bin.Recycled[0] == Path.GetFileName(stage), "The full bin was not offered exactly the pair's stage");
        Check.Require(File.Exists(stage) && File.ReadAllText(stage) == "fixture", "A full device lost the stage");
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
        public Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
            Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null) => throw new NotSupportedException();
        public bool RootExists(string path) => files.RootExists(path);
        public Task<string?> ReadDesktopFixNamesAsync(string file, CancellationToken ct) => files.ReadDesktopFixNamesAsync(file, ct);
        public void DeleteDesktopFixNames(string file) => files.DeleteDesktopFixNames(file);
        public (long Volume, string FileId, DriveType? Type) RootIdentity(string path) => throw new NotSupportedException();
        public Task<long> BinSizeAsync(IEnumerable<string> roots, CancellationToken ct) => throw new NotSupportedException();
        public Task<LocalFacts?> TryRestore(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, (string Entry, string Path) copy, Func<IContentHash> newHash, Func<Task<bool>> replacing, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => throw new NotSupportedException();
    }
}
