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
        var stage = StageNames.For(pair); File.WriteAllText(stage, "fixture");
        await StageSweep.RecycleAsync(new NoRoomBin(new LocalWrites()), pair, default);
        Check.Require(File.Exists(stage), "A full device lost the stage");
    }

    private sealed class NoRoomBin(ILocalFiles files) : ILocalFiles
    {
        public string LocalPath(string path) => files.LocalPath(path);
        public void CheckName(string path) => files.CheckName(path);
        public LocalFacts? Read(PairDef pair, string path) => files.Read(pair, path);
        public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => files.HasEntries(pair, path, unchanged);
        public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) => files.Source(pair, path, expected);
        public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => files.Folder(pair, path, expected);
        public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => files.Move(pair, from, to, expected, caseOnly);
        public Task Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null)
            => throw new InsufficientSpaceException(new IOException("full"));
        public Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
            Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Place(pair, path, source, expected, body, hash, replacing, ct, newHash);
        public (long Volume, string FileId) RootIdentity(string path) => files.RootIdentity(path);
        public Task TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => files.TrimBinAsync(pairRoots, clock, ct);
        public bool MayMoveStage(PairDef pair, string path) => true;
    }
}
