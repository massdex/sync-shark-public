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
        var bin = new NoRoomBin(new LocalWrites());
        await StageSweep.RecycleAsync(bin, pair, default);
        Check.Require(bin.Recycled.Count == 1 && bin.Recycled[0] == Path.GetFileName(stage), "The full bin was not offered exactly the pair's stage");
        Check.Require(File.Exists(stage) && File.ReadAllText(stage) == "fixture", "A full device lost the stage");
    }

    private sealed class NoRoomBin(ILocalFiles files) : ILocalFiles
    {
        public readonly List<string> Recycled = [];
        public string LocalPath(string path) => files.LocalPath(path);
        public void CheckName(string path) => files.CheckName(path);
        public LocalFacts? Read(PairDef pair, string path) => files.Read(pair, path);
        public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => files.HasEntries(pair, path, unchanged);
        public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) => files.Source(pair, path, expected);
        public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => files.Folder(pair, path, expected);
        public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => files.Move(pair, from, to, expected, caseOnly);
        public Task Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null)
        {
            Recycled.Add(path);
            throw new InsufficientSpaceException(new IOException("full"));
        }
        public Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
            Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Place(pair, path, source, expected, body, hash, replacing, ct, newHash);
        public (long Volume, string FileId) RootIdentity(string path) => files.RootIdentity(path);
        public Task TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => files.TrimBinAsync(pairRoots, clock, ct);
        public bool MayMoveStage(PairDef pair, string path) => true;
    }
}
