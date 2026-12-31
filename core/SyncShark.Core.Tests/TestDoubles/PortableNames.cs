using SyncShark.Core.Act;

namespace SyncShark.Core.Tests.TestDoubles;

/// <summary>This machine's local files under the shared safe-path name rule, the rule of a device that is not Windows.</summary>
internal class PortableNames(ILocalFiles files) : ILocalFiles
{
#if WINDOWS
    public PortableNames() : this(Convergence.PcUser.Device()) { }
#endif
    public bool RootExists(string path) => files.RootExists(path);
    public Func<IEnumerable<string>,string?,IReadOnlySet<string>?,CancellationToken,Task<IReadOnlySet<string>>>? EmptyBin { get; init; }
    public LocalSeen? ResolveFolder(PairDef pair, string path) => files.ResolveFolder(pair, path);
    public virtual string LocalPath(string path) => PathNames.NormalizeInventoryPath(path);
    public void CheckName(string path) => files.CheckName(path);
    public virtual LocalFacts? Read(PairDef pair, string path) => files.Read(pair, path);
    public virtual bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => files.HasEntries(pair, path, unchanged);
    public virtual LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) => files.Source(pair, path, expected);
    public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => files.Folder(pair, path, expected);
    public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => files.Move(pair, from, to, expected, caseOnly);
    public Task<(string Entry, string Path)?> Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Recycle(pair, path, expected, ct, newHash);
    public Task<(LocalFacts Facts, string? Kept)> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
        Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null, Action<long>? progress = null) => files.Place(pair, path, source, expected, body, hash, replacing, ct, newHash, progress);
    public (long Volume, string FileId, DriveType? Type) RootIdentity(string path) => files.RootIdentity(path);
    public Action<string,long>? BinMoved { set => files.BinMoved = value; }
    public Task<IReadOnlyList<string>> BinFoldersAsync(IEnumerable<string> roots, CancellationToken ct) => files.BinFoldersAsync(roots,ct);
    public string ShownBin(string folder) => files.ShownBin(folder);
    public Task<long> BinSizeAsync(IEnumerable<string> roots, string folder, CancellationToken ct) => files.BinSizeAsync(roots,folder,ct);
    public virtual Task<(LocalFacts Facts, string? Kept)?> TryRestore(PairDef pair, string path, RemoteFacts? source, LocalFacts? expected, (string Entry, string Path) copy, Func<IContentHash>? newHash, Func<Task<bool>> replacing, CancellationToken ct) => files.TryRestore(pair,path,source,expected,copy,newHash,replacing,ct);
    public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, int days, CancellationToken ct) => files.TrimBinAsync(pairRoots, clock, days, ct);
    public Task<IReadOnlySet<string>> LimitBinAsync(IEnumerable<string> pairRoots, long bytes, CancellationToken ct) => files.LimitBinAsync(pairRoots, bytes, ct);
    public bool MayMoveStage(PairDef pair, string path) => files.MayMoveStage(pair, path);
}
