using System.Text.Json;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

internal sealed class PairStore(Db db) : IPairStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static PairDef Pair(SqliteDataReader r) => new((string)r["id"], (string)r["name"], (long)r["enabled"] != 0, (string)r["local_root"], (string)r["remote_root"], (string)r["provider"], (string)r["connection_id"], JsonSerializer.Deserialize<PairRules>((string)r["rules_json"], Json) ?? throw new InvalidDataException(), EnumNames.TryExact<FirstRunPolicy>((string)r["first_sync_policy"], out var policy) ? policy : throw new InvalidDataException(), (long)r["first_sync_done"] != 0, StoreConnection.Num(r, "local_volume_serial")is long serial ? new(serial, (string)r["local_root_file_id"], (string)r["remote_root_id"], (string)r["remote_namespace_id"]) : null, StoreConnection.Str(r, "last_error"));
    internal static int Add(StoreConnection c, PairDef p) => c.Exec(SqlKey.AddPair, ("id", p.Id), ("name", p.Name), ("enabled", p.Enabled), ("local_root", p.LocalRoot), ("remote_root", p.RemoteRoot), ("provider", p.Provider), ("connection_id", p.ConnectionId), ("rules_json", JsonSerializer.Serialize(p.Rules, Json)), ("first_sync_policy", p.FirstSyncPolicy.ToString()), ("first_sync_done", p.FirstSyncDone), ("local_volume_serial", p.Roots?.VolumeSerial), ("local_root_file_id", p.Roots?.LocalRootFileId), ("remote_root_id", p.Roots?.RemoteRootId), ("remote_namespace_id", p.Roots?.RemoteNamespaceId), ("last_error", p.LastError));
    public Task<IReadOnlyList<PairDef>> ListAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        return Task.FromResult<IReadOnlyList<PairDef>>(c.Rows(SqlKey.ListPairs, Pair));
    }

    public ItemRow? Find(string pairId,string key) { using var c = db.Connect(); return c.Find(pairId,key); }
    public PairDef? Find(string id) { using var c = db.Connect(); return c.Rows(SqlKey.OnePair,Pair,("p",id)).SingleOrDefault(); }
    public IAsyncEnumerable<PairDef> After(string after,CancellationToken ct) => db.Stream(SqlKey.PairsAfter,Pair,[("after",after)],ct);
    public Task AddAsync(PairDef pair, CancellationToken ct) => db.Write(c => Add(c, pair), ct);
    public Task RemoveAsync(string pairId, CancellationToken ct) => db.Write(c =>
    {
        var n = c.Exec(SqlKey.RemovePair, ("p", pairId));
        DropFinished(c);
        return n;
    }, ct);
    private static void DropFinished(StoreConnection c)
    {
        if ((long)c.Scalar(SqlKey.Unfinished)! == 0)
            c.Exec(SqlKey.DropNames);
    }

    internal static void MoveExclusions(StoreConnection c, string p, string from, string to)
    {
        if (from == to) return;
        var rules = c.Rows(SqlKey.OnePair, Pair, ("p", p)).Single().Rules;
        var key = PathNames.Key(from);
        var exclusions = rules.Exclusions.Select(e => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), key)
            ? e with { Path = to + e.Path[from.Length..] } : e).ToArray();
        if (!exclusions.SequenceEqual(rules.Exclusions))
            c.Exec(SqlKey.SetRules, ("p", p), ("v", JsonSerializer.Serialize(rules with { Exclusions = exclusions }, Json)));
    }

    public Task SetRulesAsync(string pairId, PairRules rules, CancellationToken ct) => Set(SqlKey.SetRules, pairId, JsonSerializer.Serialize(rules, Json), ct);
    public Task SetDropboxIconAsync(string pairId, bool dropbox, CancellationToken ct) => db.Write(c => SetRuleFlag(c,pairId,nameof(PairRules.DropboxIcon),dropbox),ct);
    public Task SetPausedAsync(IEnumerable<string> pairIds, bool paused, CancellationToken ct, DateTimeOffset? resumeAt = null) => db.Write(c => pairIds.Sum(id => {
        var rules = c.Rows(SqlKey.OnePair, Pair, ("p", id)).Single().Rules;
        return c.Exec(SqlKey.SetRules, ("p", id), ("v", JsonSerializer.Serialize(rules with { Paused = paused, ResumeAt = paused ? resumeAt : null }, Json)));
    }), ct);
    private static int SetRuleFlag(StoreConnection c,string id,string property,bool value) => c.Exec(SqlKey.SetRuleFlag,
        ("p", id), ("path", "$." + Json.PropertyNamingPolicy!.ConvertName(property)), ("v", value));
    public Task SetNameAsync(string pairId, string name, CancellationToken ct) => Set(SqlKey.SetName, pairId, name, ct);
    public Task SetEnabledAsync(string pairId, bool enabled, CancellationToken ct) => Set(SqlKey.SetEnabled, pairId, enabled, ct);
    public Task SetPairErrorAsync(string pairId, string? error, CancellationToken ct) => Set(SqlKey.SetError, pairId, error, ct);
    private Task Set(SqlKey key, string p, object? value, CancellationToken ct) => db.Write(c => c.Exec(key, ("p", p), ("v", value)), ct);
    public Task AcceptRootsAsync(string pairId, RootIds roots, bool keep, CancellationToken ct) => db.Write(c =>
    {
        if (!keep) { ClearNames(c, pairId); c.Exec(SqlKey.ResetPair, ("p", pairId)); }
        c.Exec(SqlKey.SetRoots, ("p", pairId), ("serial", roots.VolumeSerial), ("local", roots.LocalRootFileId), ("remote", roots.RemoteRootId), ("ns", roots.RemoteNamespaceId));
        return c.Exec(SqlKey.SetError, ("p", pairId), ("v", null));
    }, ct);
    public Task BeginFirstSyncAsync(string pairId, CancellationToken ct) => db.Write(c => c.Exec(SqlKey.BeginNames, ("p", pairId)), ct);
    public Task FinishFirstSyncAsync(string pairId, CancellationToken ct) => db.Write(c =>
    {
        ClearNames(c, pairId);
        var n = c.Exec(SqlKey.FinishPair, ("p", pairId));
        DropFinished(c);
        return n;
    }, ct);
    private static void ClearNames(StoreConnection c, string p)
    {
        if ((long)c.Scalar(SqlKey.DeletedTable)! != 0)
            c.Exec(SqlKey.ClearNames, ("p", p));
    }

    public async IAsyncEnumerable<Notice> NoticesAsync(string? pairId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool ignored = false, string? after = null)
    {
        using var c = db.Connect();
        var pairs = pairId == null ? c.Rows(SqlKey.ListPairs, Pair) : c.Rows(SqlKey.OnePair, Pair, ("p", pairId));
        foreach (var pair in pairs)
        {
            var scope = new PathScope(pair, new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType);
            await foreach (var notice in db.Stream(ignored ? SqlKey.IgnoredNotices : SqlKey.Notices, ReadNotice, [("p", pair.Id),("after",after)], ct))
                if (notice.Path == null || !scope.CoversKey(Side.Local, PathNames.Key(notice.Path)))
                    yield return !ignored && notice is { Error: nameof(TextKey.RecycleUnavailable), Argument: not null, Path: {} path }
                        ? notice with { Item = c.Find(pair.Id, PathNames.Key(path)) } : notice;
        }
    }
    private static Notice ReadNotice(SqliteDataReader r)
    {
        var parts = r.GetString(2).Split('\t', 2);
        return new Notice(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), parts[0], parts.ElementAtOrDefault(1), r.GetInt32(3), r.GetInt64(4));
    }
    public Task<(bool Found, bool Unread)> RetryAsync(string pairId, string path, CancellationToken ct) => db.Write(c =>
    {
        var v = c.Scalar(SqlKey.Retry, ("p", pairId), ("k", PathNames.Key(path)));
        return (v != null, v is 1L);
    }, ct);
    private static ItemRow? VisibleNotice(StoreConnection c, string pairId, string path) =>
        c.Rows(SqlKey.VisibleNoticeRow, StoreConnection.Row, ("p", pairId), ("k", PathNames.Key(path))).SingleOrDefault();
    public ItemRow? VisibleNotice(string pairId, string path)
    {
        using var c = db.Connect();
        return VisibleNotice(c, pairId, path);
    }
    // Read the current rules and observation in the same transaction as the held-handle effect.
    public Task<bool> WithVisibleNoticeAsync(string pairId, string path, Action<PairDef, ItemRow> action, CancellationToken ct) => db.Write(c =>
    {
        if (VisibleNotice(c, pairId, path) is not {} row) return false;
        action(c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single(), row);
        return true;
    }, ct);
    public Task<bool> IgnoreAsync(string pairId, string path, CancellationToken ct, bool hidden = true) => db.Write(c => c.Exec(SqlKey.Ignore, ("p", pairId), ("k", PathNames.Key(path)), ("hidden", hidden)) > 0, ct);
}
