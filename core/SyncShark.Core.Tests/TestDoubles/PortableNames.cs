namespace SyncShark.Core.Tests.TestDoubles;

/// <summary>Local files of a device whose names follow only the shared safe-path rule; nothing else is reachable.</summary>
internal sealed class PortableNames : ILocalFiles
{
    public string LocalPath(string path) => PathNames.NormalizeInventoryPath(path);
    public void CheckName(string path) => throw new NotSupportedException();
    public LocalFacts? Read(PairDef pair, string path) => throw new NotSupportedException();
    public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => throw new NotSupportedException();
    public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) => throw new NotSupportedException();
    public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => throw new NotSupportedException();
    public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => throw new NotSupportedException();
    public Task Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) => throw new NotSupportedException();
    public Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
        Func<Task<bool>> canRemoveFolder, CancellationToken ct, Func<IContentHash>? newHash = null) => throw new NotSupportedException();
    public (long Volume, string FileId) RootIdentity(string path) => throw new NotSupportedException();
    public Task TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct) => throw new NotSupportedException();
    public Task RecycleStagesAsync(PairDef pair, CancellationToken ct) => throw new NotSupportedException();
}
