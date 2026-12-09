using System.Text.Json;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

internal sealed class PairStore(Db db) : IPairStore
{
    // Column positions in the folder-counts result.
    private const int FilesColumn = 0, BytesColumn = 1;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static PairDef Pair(SqliteDataReader r) => new((string)r["id"], (string)r["name"], (string)r["local_root"], (string)r["remote_root"], (string)r["provider"], (string)r["connection_id"], JsonSerializer.Deserialize<PairRules>((string)r["rules_json"], Json) ?? throw new InvalidDataException(), StoreConnection.Num(r, "local_volume_serial")is long serial ? new(serial, (string)r["local_root_file_id"], (string)r["remote_root_id"], (string)r["remote_namespace_id"]) : null, StoreConnection.Str(r, "last_error"));
    internal static int Add(StoreConnection c, PairDef p) => c.Exec(SqlKey.AddPair, ("id", p.Id), ("name", p.Name), ("local_root", p.LocalRoot), ("remote_root", p.RemoteRoot), ("provider", p.Provider), ("connection_id", p.ConnectionId), ("rules_json", JsonSerializer.Serialize(p.Rules, Json)), ("local_volume_serial", p.Roots?.VolumeSerial), ("local_root_file_id", p.Roots?.LocalRootFileId), ("remote_root_id", p.Roots?.RemoteRootId), ("remote_namespace_id", p.Roots?.RemoteNamespaceId), ("last_error", p.LastError));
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

    // Rules, pending ranges and pending removals under from follow a move. copy keeps the old rules too:
    // a rule root renamed on one side while the other side still holds the old path. A destination that already has a record keeps it.
    internal static void MoveExclusions(StoreConnection c, string p, string from, string to, bool copy = false)
    {
        var key = PathNames.Key(from);
        if (key == PathNames.Key(to)) return;
        var rules = c.Rows(SqlKey.OnePair, Pair, ("p", p)).Single().Rules;
        bool Under(string path) => PathNames.IsSelfOrUnderKey(PathNames.Key(path), key);
        string Moved(string path) => to + path[from.Length..];
        IReadOnlyList<T> Follow<T>(IReadOnlyList<T> list, Func<T, string> path, Func<T, string, T> with, bool keepOld)
        {
            if (!list.Any(e => Under(path(e)))) return list;
            var taken = list.Where(e => keepOld || !Under(path(e))).Select(e => PathNames.Key(path(e))).ToHashSet(PathNames.Comparer);
            var moved = list.Where(e => Under(path(e))).Select(e => with(e, Moved(path(e)))).Where(e => taken.Add(PathNames.Key(path(e)))).ToHashSet();
            // In place for a move, appended for a copy; one record per key.
            return keepOld ? [.. list, .. moved] : list.Select(e => Under(path(e)) ? (with(e, Moved(path(e))), true) : (e, false))
                .Where(x => !x.Item2 || moved.Contains(x.Item1)).Select(x => x.Item1).ToArray();
        }
        var next = rules with
        {
            Exclusions = Follow(rules.Exclusions, e => e.Path, (e, v) => e with { Path = v }, copy),
            FirstSyncs = copy ? rules.FirstSyncs : Follow(rules.FirstSyncs, e => e.Path, (e, v) => e with { Path = v }, false),
            Removals = copy ? rules.Removals : Follow(rules.Removals, e => e.Path, (e, v) => e with { Path = v }, false)
        };
        if (!ReferenceEquals(next.Exclusions, rules.Exclusions) || !ReferenceEquals(next.FirstSyncs, rules.FirstSyncs) || !ReferenceEquals(next.Removals, rules.Removals))
            c.Exec(SqlKey.SetRules, ("p", p), ("v", JsonSerializer.Serialize(next, Json)));
    }

    public Task SetRulesAsync(string pairId, PairRules rules, CancellationToken ct) => Set(SqlKey.SetRules, pairId, JsonSerializer.Serialize(rules, Json), ct);
    public Task SetDropboxIconAsync(string pairId, bool dropbox, CancellationToken ct) => db.Write(c => SetRuleFlag(c,pairId,nameof(PairRules.DropboxIcon),dropbox),ct);
    public Task SetPausedAsync(IEnumerable<string> pairIds, bool paused, CancellationToken ct, DateTimeOffset? resumeAt = null) => db.Write(c => pairIds.Sum(id => {
        var rules = c.Rows(SqlKey.OnePair, Pair, ("p", id)).Single().Rules;
        return c.Exec(SqlKey.SetRules, ("p", id), ("v", JsonSerializer.Serialize(rules with { Paused = paused, ResumeAt = resumeAt }, Json)));
    }), ct);
    private static int SetRuleFlag(StoreConnection c,string id,string property,bool value) => c.Exec(SqlKey.SetRuleFlag,
        ("p", id), ("path", "$." + Json.PropertyNamingPolicy!.ConvertName(property)), ("v", value));
    public Task SetNameAsync(string pairId, string name, CancellationToken ct) => Set(SqlKey.SetName, pairId, name, ct);
    public Task SetPairErrorAsync(string pairId, string? error, CancellationToken ct) => Set(SqlKey.SetError, pairId, error, ct);
    private Task Set(SqlKey key, string p, object? value, CancellationToken ct) => db.Write(c => c.Exec(key, ("p", p), ("v", value)), ct);
    public Task AcceptRootsAsync(PairDef target, RootIds roots, FirstSyncRange? first, CancellationToken ct) => db.Write(c =>
    {
        var pairId = target.Id; var stored = c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single();
        if (stored.ConnectionId != target.ConnectionId || stored.RemoteRoot != target.RemoteRoot)
        {
            // Another Dropbox folder starts the pair afresh, as pair add does: removing the row takes every record kept for the old folder with it.
            if (first == null || stored.Rules.FirstSynced) throw new InvalidDataException(Text.Get(TextKey.PairAccountLocked, (TextArg.Pair, pairId)));
            c.Exec(SqlKey.RemovePair, ("p", pairId));
            return Add(c, stored with { ConnectionId = target.ConnectionId, RemoteRoot = target.RemoteRoot, Roots = roots, LastError = null,
                Rules = stored.Rules with { FirstSyncs = [first], Removals = [] } });
        }
        if (first != null)
        {
            // A new whole-pair first sync; pending folder ranges keep their own choices.
            var rules = stored.Rules;
            ObservedStore.Scope(c, pairId);
            ClearNames(c, pairId, "");
            c.Exec(SqlKey.ResetPair, ("p", pairId));
            c.Exec(SqlKey.SetRules, ("p", pairId), ("v", JsonSerializer.Serialize(rules with { FirstSyncs = [.. rules.FirstSyncs.Where(r => r.Path.Length != 0), first] }, Json)));
        }
        c.Exec(SqlKey.SetRoots, ("p", pairId), ("serial", roots.VolumeSerial), ("local", roots.LocalRootFileId), ("remote", roots.RemoteRootId), ("ns", roots.RemoteNamespaceId));
        return c.Exec(SqlKey.SetError, ("p", pairId), ("v", null));
    }, ct);
    public Task BeginFirstSyncAsync(string pairId, string rangeKey, CancellationToken ct) => db.Write(c =>
    {
        ObservedStore.Scope(c, pairId);
        return c.Exec(SqlKey.BeginNames, ("p", pairId), ("k", rangeKey));
    }, ct);
    public Task<bool> SettleAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
    {
        var rules = c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single().Rules;
        var key = PathNames.Key(range.Path);
        ObservedStore.Scope(c, pairId);
        // A later Save may have replaced the range or added one inside it; either keeps it pending.
        if (!rules.FirstSyncs.Any(range.SameAction) || rules.FirstSyncs.Any(r => !r.SameAction(range) && (key.Length == 0 ? r.Path.Length != 0 : PathNames.IsUnderKey(PathNames.Key(r.Path), key)))
            || (long)c.Scalar(SqlKey.RangeDirty, ("p", pairId), ("k", key))! != 0) return false;
        ClearNames(c, pairId, key);
        c.Exec(SqlKey.SetRules, ("p", pairId), ("v", JsonSerializer.Serialize(rules with { FirstSyncs = rules.FirstSyncs.Where(r => !r.SameAction(range)).ToArray(), FirstSynced = rules.FirstSynced || key.Length == 0 }, Json)));
        DropFinished(c);
        return true;
    }, ct);
    /// <summary>Records that a range's Repair completed, unless a later Save replaced the range.</summary>
    public Task MarkScannedAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
    {
        var rules = c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single().Rules;
        if (!rules.FirstSyncs.Any(range.SameAction)) return 0;
        return c.Exec(SqlKey.SetRules, ("p", pairId), ("v", JsonSerializer.Serialize(rules with { FirstSyncs = rules.FirstSyncs.Select(r => r.SameAction(range) ? r with { Scanned = true } : r).ToArray() }, Json)));
    }, ct);
    private static void ClearNames(StoreConnection c, string p, string key)
    {
        if ((long)c.Scalar(SqlKey.DeletedTable)! != 0)
            c.Exec(SqlKey.ClearNames, ("p", p), ("k", key));
    }

    public async IAsyncEnumerable<Notice> NoticesAsync(string? pairId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool ignored = false, string? after = null, string? reason = null, string? search = null)
    {
        using var c = db.Connect();
        var pairs = pairId == null ? c.Rows(SqlKey.ListPairs, Pair) : c.Rows(SqlKey.OnePair, Pair, ("p", pairId));
        var find = search == null ? null : PathNames.Key(search);
        foreach (var pair in pairs)
        {
            var scope = Scope(pair);
            // Derived, not stored: a one-side folder whose emptied side holds something, merged in key order for paging.
            var derived = new Queue<Notice>(ignored ? [] : Appeared(c, pair).Where(n => (after == null || string.CompareOrdinal(PathNames.Key(n.Path!), after) > 0)
                && (reason == null || n.Error == reason) && (find == null || PathNames.Key(n.Path!).Contains(find, StringComparison.Ordinal)))
                .OrderBy(n => PathNames.Key(n.Path!), StringComparer.Ordinal));
            var stored = reason == null ? db.Stream(ignored ? SqlKey.IgnoredNotices : SqlKey.Notices, ReadNotice, [("p", pair.Id),("after",after),("search",find)], ct)
                : db.Stream(SqlKey.NoticeReasonPage, ReadNotice, [("p", pair.Id), ("ignored", ignored), ("reason", reason), ("after", after), ("search", find)], ct);
            await foreach (var notice in stored)
            {
                if (notice.Path != null && scope.HidesKey(Side.Local, PathNames.Key(notice.Path))) continue;
                while (notice.Path != null && derived.TryPeek(out var next) && string.CompareOrdinal(PathNames.Key(next.Path!), PathNames.Key(notice.Path)) <= 0) yield return derived.Dequeue();
                yield return !ignored && notice is { Error: nameof(TextKey.RecycleUnavailable), Argument: not null, Path: {} path }
                    ? notice with { Item = c.Find(pair.Id, PathNames.Key(path)) } : notice;
            }
            while (derived.TryDequeue(out var rest)) yield return rest;
        }
    }
    /// <summary>Notices per reason from the reason index, hiding the same rows the listing hides and matching search as the listing does;
    /// derived reasons count their rows.</summary>
    public async Task<IReadOnlyDictionary<string, long>> NoticeCountsAsync(string pairId, bool ignored, CancellationToken ct, string? search = null)
    {
        var find = search == null ? null : PathNames.Key(search);
        using var c = db.Connect();
        var pair = c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single();
        var scope = Scope(pair);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        await foreach (var (reason, key) in db.Stream(SqlKey.NoticeCounts, r => (r.GetString(0), r.GetString(1)), [("p", pairId), ("ignored", ignored), ("search", find)], ct))
            if (!scope.HidesKey(Side.Local, key)) counts[reason] = counts.GetValueOrDefault(reason) + 1;
        if (!ignored) foreach (var n in Appeared(c, pair).Where(n => find == null || PathNames.Key(n.Path!).Contains(find, StringComparison.Ordinal))) counts[n.Error] = counts.GetValueOrDefault(n.Error) + 1;
        return counts;
    }
    private static PathScope Scope(PairDef pair) => new(pair, new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType);
    private static IEnumerable<Notice> Appeared(StoreConnection c, PairDef pair)
    {
        foreach (var rule in pair.Rules.Exclusions)
            if (rule.Kept != Kept.Both && c.Find(pair.Id, PathNames.Key(rule.Path)) is { } root && (rule.Kept == Kept.Remote ? root.Local : (object?)root.Remote) != null)
                yield return new(pair.Id, rule.Path, rule.Kept == Kept.Remote ? nameof(TextKey.InfoAppearedOnPc) : nameof(TextKey.InfoAppearedInDropbox), null, 0, 0, root);
    }
    private static Notice ReadNotice(SqliteDataReader r)
    {
        var parts = r.GetString(2).Split('\t', 2);
        return new Notice(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), parts[0], parts.ElementAtOrDefault(1), r.GetInt32(3), r.GetInt64(4));
    }
    public Task<(bool Found, bool Unread)> RetryAsync(string pairId, string path, CancellationToken ct, string? notice = null) => db.Write(c =>
    {
        var v = c.Scalar(SqlKey.Retry, ("p", pairId), ("k", PathNames.Key(path)), ("notice", notice), ("wasIgnored", false));
        return (v != null, v is 1L);
    }, ct);
    private static ItemRow? VisibleNotice(StoreConnection c, string pairId, string path) =>
        c.Rows(SqlKey.VisibleNoticeRow, StoreConnection.Row, ("p", pairId), ("k", PathNames.Key(path))).SingleOrDefault();
    public ItemRow? VisibleNotice(string pairId, string path)
    {
        using var c = db.Connect();
        return VisibleNotice(c, pairId, path);
    }
    // One open per read, not per lookup: opening a connection costs more than a keyed row read, and a rename set looks up several rows per line.
    public T Lookup<T>(string pairId, Func<Func<string, ItemRow?>, Func<string, ItemRow?>, T> read)
    {
        using var c = db.Connect();
        return read(key => c.Find(pairId, key), path => VisibleNotice(c, pairId, path));
    }
    // Each key is read once per read: load reads a set of keys in one query, and find (by key) and visible (by path) read a key not yet loaded.
    // The rows held are the keys this read asked for, released when it returns.
    public T PreviewLookup<T>(string pairId, Func<Func<string, ItemRow?>, Func<string, ItemRow?>, Action<IEnumerable<string>>, T> read)
    {
        using var c = db.Connect();
        var rows = new Dictionary<string, (ItemRow? Row, bool Visible)>(StringComparer.Ordinal);
        void Load(IEnumerable<string> keys)
        {
            var asked = keys.Where(k => !rows.ContainsKey(k)).Distinct(StringComparer.Ordinal).ToArray();
            if (asked.Length == 0) return;
            foreach (var key in asked) rows[key] = (null, false);
            foreach (var (row, visible) in c.Rows(SqlKey.ReadRows, r => (StoreConnection.Row(r), (long)r["visible"] == 1), ("p", pairId), ("keys", JsonSerializer.Serialize(asked))))
                rows[row.Key] = (row, visible);
        }
        (ItemRow? Row, bool Visible) Read(string key)
        {
            if (!rows.ContainsKey(key)) Load([key]);
            return rows[key];
        }
        return read(key => Read(key).Row, path => Read(PathNames.Key(path)) is (var row, true) ? row : null, Load);
    }
    // Read the current rules and observation in the same transaction as the held-handle effect.
    public Task<bool> WithVisibleNoticeAsync(string pairId, string path, Action<PairDef, ItemRow> action, CancellationToken ct) => db.Write(c =>
    {
        if (VisibleNotice(c, pairId, path) is not {} row) return false;
        action(c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single(), row);
        return true;
    }, ct);
    /// <summary>One Save: plan reads the pair and rows in the transaction and returns the new rules and the range effects; all are written together.</summary>
    public Task<T> SaveRulesAsync<T>(string pairId, Func<PairDef, Func<string, ItemRow?>, (PairRules Rules, IReadOnlyList<RangeEffect> Effects, T Result)> plan, CancellationToken ct) => db.Write(c =>
    {
        var pair = c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single();
        var (rules, effects, result) = plan(pair, key => c.Find(pairId, key));
        c.Exec(SqlKey.SetRules, ("p", pairId), ("v", JsonSerializer.Serialize(rules, Json)));
        // A rule's own root is never decided again, so a note left on it by the old state would never clear.
        foreach (var e in rules.Exclusions.Except(pair.Rules.Exclusions)) c.Exec(SqlKey.ClearNotice, ("p", pairId), ("k", PathNames.Key(e.Path)));
        foreach (var effect in effects)
        {
            if (effect.Clear != BaseClear.None) BaseStore.ClearBase(c, pairId, effect.Key, effect.Clear == BaseClear.All);
            if (effect.MarkDue) c.Exec(SqlKey.MarkDue, ("p", pairId), ("k", effect.Key));
        }
        return result;
    }, ct);
    /// <summary>Files and bytes Sync Shark recorded under key on one side, from one indexed range aggregate.</summary>
    public (long Files, long Bytes) Counts(string pairId, string key, Side side)
    {
        using var c = db.Connect();
        return c.Rows(SqlKey.FolderCounts, r => (r.GetInt64(FilesColumn), r.GetInt64(BytesColumn)), ("p", pairId), ("k", key), ("side", (int)side)).Single();
    }
    /// <summary>Ends a removal pass: deletes its entry, clears the range's baseline and leaves the root notice when items stayed.</summary>
    public Task FinishRemovalAsync(string pairId, PendingRemoval removal, string? notice, CancellationToken ct) => db.Write(c =>
    {
        var rules = c.Rows(SqlKey.OnePair, Pair, ("p", pairId)).Single().Rules;
        if (!rules.Removals.Contains(removal)) return 0;
        var key = PathNames.Key(removal.Path);
        c.Exec(SqlKey.SetRules, ("p", pairId), ("v", JsonSerializer.Serialize(rules with { Removals = rules.Removals.Where(r => r != removal).ToArray() }, Json)));
        BaseStore.ClearBase(c, pairId, key, true);
        return notice == null ? 0 : c.Exec(SqlKey.SetNotice, ("p", pairId), ("k", key), ("note", notice));
    }, ct);
    /// <summary>Makes every visible names notice of the pair due, so its next decision records it again for the automatic rename.</summary>
    public Task NameNoticesDueAsync(string pairId, CancellationToken ct) => db.Write(c => c.Exec(SqlKey.NameNoticesDue, ("p", pairId), ("reason", nameof(TextKey.FailNameForbidden))), ct);
    public Task<bool> IgnoreAsync(string pairId, string path, CancellationToken ct, bool hidden = true, string? notice = null) => db.Write(c => c.Exec(SqlKey.Ignore, ("p", pairId), ("k", PathNames.Key(path)), ("hidden", hidden), ("notice", notice), ("wasIgnored", !hidden)) > 0, ct);
}
