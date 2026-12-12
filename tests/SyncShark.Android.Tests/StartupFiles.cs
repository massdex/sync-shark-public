namespace SyncShark.Android.Tests;

/// <summary>Observes the real host startup after membership creation, before StartAsync returns.</summary>
internal sealed class StartupFiles(ILocalFiles files, Func<Task> atTrim) : ILocalFiles
{
    public string LocalPath(string path) => files.LocalPath(path);
    public void CheckName(string path) => files.CheckName(path);
    public LocalFacts? Read(PairDef pair, string path) => files.Read(pair, path);
    public bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null) => files.HasEntries(pair, path, unchanged);
    public LocalReadStream Source(PairDef pair, string path, LocalFacts? expected) => files.Source(pair, path, expected);
    public LocalFacts Folder(PairDef pair, string path, LocalFacts? expected) => files.Folder(pair, path, expected);
    public LocalFacts Move(PairDef pair, string from, string to, LocalFacts? expected, bool caseOnly) => files.Move(pair, from, to, expected, caseOnly);
    public Task Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Recycle(pair, path, expected, ct, newHash);
    public Task<LocalFacts> Place(PairDef pair, string path, RemoteFacts source, LocalFacts? expected, Stream body, IContentHash hash,
        Func<Task<bool>> replacing, CancellationToken ct, Func<IContentHash>? newHash = null) => files.Place(pair, path, source, expected, body, hash, replacing, ct, newHash);
    public (long Volume, string FileId) RootIdentity(string path) => files.RootIdentity(path);
    public async Task TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct)
    {
        await files.TrimBinAsync(pairRoots, clock, ct);
        await atTrim();
    }
    public bool MayMoveStage(PairDef pair, string path) => files.MayMoveStage(pair, path);
}
