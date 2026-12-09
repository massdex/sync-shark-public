using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Dropbox;
using SyncShark.Host;
using System.Text.Json;

namespace SyncShark.Android.Tests;

/// <summary>Runs an isolated in-process host over the Android adapters and synthetic Dropbox accounts.</summary>
internal sealed class TestHost(Context context, string? key = null) : IAsyncDisposable, ILog, SignIn.IAuthorizer
{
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
    internal async Task DeleteCursor(string id)
    {
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(Disk.State, "fixture.db"), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        await db.OpenAsync();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM cursor WHERE pair_id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        Check.Require(await cmd.ExecuteNonQueryAsync() == 1, "Missing fixture cursor");
    }
    internal Task Start() => host!.StartAsync(default);
    internal async Task Stop()
    {
        if (host != null) await host.StopAsync(default);
        host = null;
        Observer = null;
    }
    internal async Task<JsonElement> Call<T>(string method, T arguments)
    {
        var reply = await api.Call(method, arguments);
        Check.Require(reply.IsOk(), $"{method}: {reply.Status} {reply.Reason}");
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
            if (e.Bytes == null) cloud.User.CreateFolder(path); else cloud.User.Create(path, e.Bytes, e.Modified?.ToUnixTimeSeconds());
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
    internal async Task Settle()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            bool quiet = true;
            foreach (var (id, cloud) in Accounts)
            {
                var info = await Call("pair.get", new PairId(id, true));
                var pair = Definition(id);
                if (pair.LastError != null) continue;
                if (!info.TryGetProperty("phase", out var phase) || phase.GetString() != "Idle" || Observer == null ||
                    !Observer.CaughtUp(id, Observer.Head()) || await Store.Observed.RemoteCursorAsync(id, default) != cloud.Snapshot(pair.RemoteRoot).Cursor)
                    quiet = false;
                await foreach (var dirty in Store.Observed.DirtyKeysAsync(id, default))
                    if (!dirty.Ignored && dirty.NextTryMs != long.MaxValue && Store.Pairs.VisibleNotice(id, dirty.Key) == null) quiet = false;
            }
            if (quiet) return;
            await Task.Yield();
        }
    }
    internal async Task Save(string id, string path, string state) => await Call("pair.setExclusion", new SetExclusion(id, [new(path, state)]));
    public async ValueTask DisposeAsync()
    {
        try { await Stop(); } finally { http.Dispose(); Disk.Dispose(); }
    }
}
