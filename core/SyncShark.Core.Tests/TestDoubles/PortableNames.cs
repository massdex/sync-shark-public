using SyncShark.Core.Act;

namespace SyncShark.Core.Tests.TestDoubles;

/// <summary>This machine's local files under the shared safe-path name rule, the rule of a device that is not Windows.</summary>
internal class PortableNames(ILocalFiles files) : ILocalFiles
{
#if WINDOWS
    public PortableNames() : this(Convergence.PcUser.Device()) { }
#endif
    public bool RootExists(string path) => files.RootExists(path);
    public Task<string?> ReadDesktopFixNamesAsync(string file, CancellationToken ct) => files.ReadDesktopFixNamesAsync(file, ct);
    public void DeleteDesktopFixNames(string file) => files.DeleteDesktopFixNames(file);
    public Func<IEnumerable<string>,CancellationToken,Task<IReadOnlySet<string>>>? EmptyBin { get; init; }
    public LocalSeen? ResolveFolder(PairDef pair, string path) => files.ResolveFolder(pair, path);
    public virtual string LocalPath(string path) => PathNames.NormalizeInventoryPath(path);
    public void CheckName(string path) => files.CheckName(path);
    public virtual LocalFacts? Read(PairDef pair, string path) => files.Read(pair, path);
    public virtual bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => files.HasEntries(pair, path, unchanged);
    public virtual LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) => files.Source(pair, path, expected);
    public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => files.Folder(pair, path, expected);
    public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => files.Move(pair, from, to, expected, caseOnly);
    public Task<(string Entry, string Path)?> Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Recycle(pair, path, expected, ct, newHash);
    public Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
        Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Place(pair, path, source, expected, body, hash, replacing, ct, newHash);
    public (long Volume, string FileId, DriveType? Type) RootIdentity(string path) => files.RootIdentity(path);
    public Task<long> BinSizeAsync(IEnumerable<string> roots, CancellationToken ct) => files.BinSizeAsync(roots,ct);
    public Task<LocalFacts?> TryRestore(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, (string Entry, string Path) copy, Func<IContentHash> newHash, Func<Task<bool>> replacing, CancellationToken ct) => files.TryRestore(pair,path,source,expected,copy,newHash,replacing,ct);
    public Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => files.TrimBinAsync(pairRoots, clock, ct);
    public bool MayMoveStage(PairDef pair, string path) => files.MayMoveStage(pair, path);
}
