using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Dropbox;
using SyncShark.Host;
using System.Text.Json;
using SyncShark.Core.Tests.TestDoubles;
using Microsoft.Data.Sqlite;

namespace SyncShark.Android.Tests;

/// <summary>Runs an isolated in-process host over the Android adapters and synthetic Dropbox accounts.</summary>
internal sealed class TestHost(Context context, string? key = null) : IAsyncDisposable, ILog, SignIn.IAuthorizer
{
    internal readonly FakeTimeProvider Clock = new();
    internal readonly TestStorage Disk = new(context, key);
    internal readonly Dictionary<string, FakeDropbox> Accounts = [];
    private readonly HttpClient http = new();
    private global::SyncShark.Host.Host? host;
    private HostApi api = null!;
    internal Db Store { get; private set; } = null!;
    internal ChangeObserver? Observer { get; private set; }
    internal string Parent => Path.Combine(Disk.Root, "Parent");
    internal PairDef Definition(string id) => Store.Pairs.Find(id) ?? throw new InvalidDataException(id);
    public void Line(string text) => global::Android.Util.Log.Info("SyncTests", text);
    public Task<(string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId, IReadOnlyList<string> Scopes)> AuthorizeAsync(DropboxApi api, CancellationToken ct) => throw new NotSupportedException();
    internal async Task Open(Func<ILocalObserver, ILocalObserver>? wrap = null)
    {
        var files = Disk.Files;
        var settings = SettingsParser.Load();
        var dbPath = Path.Combine(Disk.State, "fixture.db");
        Store = await Db.OpenAsync(dbPath, files, default);
        host = new(id => (Accounts[id], Accounts[id]), files, (_, store) => { Observer = new(store, wrap == null ? settings : settings with { StoreBatchRows = 1 }); return wrap?.Invoke(Observer) ?? Observer; });
        host.Attach(Store, null, dbPath, Disk.State, () => { });
        var credentials = new CredentialStore(_ => null, (_, _) => throw new NotSupportedException(), _ => throw new NotSupportedException());
        api = new(host, new Commands(Disk.State, new DropboxApi(http, TimeProvider.System, settings, this), credentials, this));
    }
    internal SqliteConnection Database() => new(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Disk.State, "fixture.db"), Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
    internal async Task DeleteCursor(string id)
    {
        using var db = Database();
        await db.OpenAsync();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM cursor WHERE pair_id=$id AND side=$side";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$side", (int)Side.Remote);
        Check.Require(await cmd.ExecuteNonQueryAsync() == 1, "Missing fixture cursor");
    }
    internal Task Start() => host!.StartAsync(default);
    internal async Task Stop()
    {
        if (host != null) await host.StopAsync(default);
        host = null;
        Observer = null;
    }
    internal async Task<JsonElement> Call<T>(string method, T arguments, string expected = ApiResult.Ok)
    {
        var reply = await api.Call(method, arguments);
        Check.Require(reply.Status == expected, $"{method}: {reply.Status} {reply.Reason}");
        return reply.Value is JsonElement json ? json : default;
    }
    internal async Task Add(PairStart config, CaseRow? scenario = null)
    {
        var local = scenario?.World == WorldKind.Nested && Accounts.Count != 0 ? Path.Combine(Parent, "Child") : Parent;
        Directory.CreateDirectory(local);
        string remote = "/" + Path.GetFileName(local);
        var cloud = new FakeDropbox(TimeProvider.System) { Clock = config.Clock, UploadBatchMaximum = scenario?.TurnSize ?? Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch),
            ChildrenFirstTombstones = scenario?.ChildrenFirstTombstones ?? false, ContinuationLatency = scenario?.ContinuationLatency ?? default };
        Accounts.Add(config.Pair, cloud);
        cloud.User.CreateFolder(remote);
        foreach (var e in config.RemoteTree)
        {
            var path = PathNames.RootedDropboxPath(remote, e.Path);
            if (e.Bytes == null) cloud.User.CreateFolder(path); else cloud.User.Create(path, e.Bytes, (e.Modified ?? Clock.GetUtcNow()).ToUnixTimeSeconds());
            if (e.Access == EntryAccess.Unreadable) cloud.SeedUnreadable(path);
        }
        foreach (var (path, deletion) in config.Deletions) cloud.SeedDeletion(PathNames.RootedDropboxPath(remote, path), deletion);
        var ids = await cloud.RootIdAsync(remote, default);
        var rules = config.Rules ?? new([], []);
        if (!config.FirstSyncDone) rules = rules with { FirstSyncs = [new("", config.Policy, OneSidePolicy.RespectDeletes)] };
        var pair = Disk.Pair(config.Pair, local, remote, rules, ids.FolderId, ids.NamespaceId);
        await Store.Pairs.AddAsync(pair, default);
        if (config.BaseRows == null) return;
        foreach (var (path, basis) in config.BaseRows)
        {
            var localFacts = Disk.Files.Read(pair, path)! with { IsFolder = basis.IsFolder, Size = basis.LocalSize ?? 0, MtimeTicks = basis.LocalMtimeTicks ?? 0 };
            var prior = basis.RemoteHash == null ? null : (await cloud.ReadOneAsync(PathNames.RootedDropboxPath(remote, path), default)).Facts! with {
                IsFolder = basis.IsFolder, Rev = basis.RemoteRev, Hash = basis.RemoteHash, Size = basis.RemoteSize!.Value, Modified = basis.RemoteModified!.Value };
            var row = new ItemRow(PathNames.Key(path), path, null, null, null, null, null, 0, null);
            await Store.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, localFacts, prior, null, null, 0)], default);
        }
    }
    internal async Task Settle(CaseRow? scenario = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        string? previous = null;
        while (true)
        {
            var signature = new List<string>();
            bool quiet = true;
            var head = Observer?.Head();
            foreach (var (id, cloud) in Accounts)
            {
                var info = await Call("pair.get", new PairId(id, true));
                var pair = Definition(id);
                var expected = scenario?.Expected.SingleOrDefault(e => e.Pair == id);
                Check.Require(pair.LastError == expected?.PairError?.ToString(), $"{id}: unexpected pair error {pair.LastError}");
                var cursor = await Store.Observed.RemoteCursorAsync(id, default);
                var remote = TreeCompare.Remote(cloud, pair.RemoteRoot);
                quiet &= info.TryGetProperty("phase", out var phase) && phase.GetString() == "Idle" && head != null && Observer!.CaughtUp(id, head) && cursor == remote.Cursor;
                var notices = await Notices(id);
                await foreach (var dirty in Store.Observed.DirtyKeysAsync(id, default))
                    if (!dirty.Ignored && dirty.NextTryMs != long.MaxValue && !(expected?.State == EndState.Failing && notices.Any(n => n.Path != null && PathNames.Key(n.Path) == dirty.Key && n.Cause.ToString().StartsWith("Fail", StringComparison.Ordinal) && expected.Notices.Contains(n)))) quiet = false;
                signature.Add($"{id} head={head} phase={phase} cursor={cursor}/{remote.Cursor} notices=[{string.Join(",", notices)}] local={Versions(TreeCompare.Local(pair.LocalRoot, true))} remote={Versions(remote.Tree)}");
            }
            signature.Add(string.Join(",", Directory.EnumerateFiles(Disk.State, ResourceNames.LogPattern).Order().Select(file => new FileInfo(file).Length)));
            var current = string.Join("; ", signature);
            if (quiet && current == previous && Observer?.Head() == head) return;
            if (timeout.IsCancellationRequested) throw new TimeoutException("Did not settle: " + current);
            previous = quiet ? current : null;
            await Task.Yield();
        }
    }
    internal async Task<HashSet<ExpectedNotice>> Notices(string id)
    {
        var result = new HashSet<ExpectedNotice>();
        await foreach (var n in Store.Pairs.NoticesAsync(id, default)) result.Add(new(n.Path, Enum.Parse<TextKey>(n.Error)));
        return result;
    }
    internal static string Versions(IEnumerable<TreeEntry> tree) => string.Join(",", tree.OrderBy(e => e.Path, StringComparer.Ordinal)
        .Select(e => $"{e.Path}:{e.Access}:{(e.Bytes == null ? "/" : VersionLedger.Id(e.Bytes))}"));
    internal async Task<string> Describe(Exception failure)
    {
        var details = new List<string> { failure.Message };
        foreach (var file in Directory.EnumerateFiles(Disk.State, ResourceNames.LogPattern))
            details.Add(Path.GetFileName(file) + ": " + string.Join(" | ", File.ReadLines(file).Where(line => line.Contains(nameof(TextKey.StageRepair), StringComparison.Ordinal))));
        foreach (var (id, cloud) in Accounts)
        {
            try
            {
                var pair = Definition(id);
                var notices = await Notices(id);
                var local = TreeCompare.Local(pair.LocalRoot, true).ToArray();
                var remote = TreeCompare.Remote(cloud, pair.RemoteRoot);
                var info = await Call("pair.get", new PairId(id, true));
                details.Add($"{id} phase={info.GetProperty("phase")} error={pair.LastError} head={Observer?.Head()} cursor={await Store.Observed.RemoteCursorAsync(id, default)}/{remote.Cursor} notices=[{string.Join(",", notices)}] local={Versions(local)} remote={Versions(remote.Tree)}");
                foreach (var path in local.Concat(remote.Tree).Select(e => e.Path).Distinct(StringComparer.Ordinal))
                {
                    var observed = Store.Pairs.Find(id, PathNames.Key(path));
                    details.Add($"{path}: disk={LocalInventory.Read(pair, path)} observed={observed?.LocalName}/{observed?.Local} remote={observed?.RemoteName}/{observed?.Remote}");
                }
            }
            catch (Exception error) { details.Add($"{id}: diagnostic snapshot unavailable: {error.Message}"); }
        }
        return string.Join("; ", details);
    }
    internal async Task Save(string id, string path, string state) => await Call("pair.setExclusion", new SetExclusion(id, [new(path, state)]));
    public async ValueTask DisposeAsync()
    {
        try { await Stop(); } finally { http.Dispose(); Disk.Dispose(); }
    }
}
