using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SyncShark.Core.Store;

// One IPairStore implementation: each member is a short transaction over the pair's rows, so a split would divide one store contract.
internal sealed class PairStore(Db db) : IPairStore
{
    private const int FilesColumn = 0, BytesColumn = 1;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // A pair is its row, which holds its sync state, joined with its definition in the settings; a row with no definition is no pair.
    private static PairDef? Pair(SettingsFile settings, SqliteDataReader r)
    {
        var id = (string)r["id"];
        if (!settings.Pairs.TryGetValue(id, out var d)) return null;
        var state = JsonSerializer.Deserialize<PairRules>((string)r["state_json"], Json) ?? throw new InvalidDataException(id);
        var since = state.Exclusions.ToLookup(e => PathNames.Key(e.Path), e => e.Since);
        var rules = state with { Exclusions = [.. d.Exclusions.Select(e => e with { Since = since[PathNames.Key(e.Path)].FirstOrDefault() })], Ignores = d.Ignores,
            NewFilesOnlineOnly = d.NewFilesOnlineOnly, DropboxIcon = d.DropboxIcon, Paused = d.Paused || state.ResumeAt != null, FixWindowsNames = d.FixWindowsNames };
        return new(id, d.Name, d.LocalRoot, d.RemoteRoot, d.Provider, d.ConnectionId, rules, StoreConnection.Num(r, "local_volume_serial")is long serial ? new(serial, (string)r["local_root_file_id"], (string)r["remote_root_id"], (string)r["remote_namespace_id"]) : null, StoreConnection.Str(r, "last_error"))
            { LocalDriveType = (DriveType?)StoreConnection.Num(r, "local_drive_type") };
    }
    private static List<PairDef> Pairs(StoreConnection c, SqlKey key, params (string, object?)[] args) => [.. c.Rows(key, r => Pair(c.Settings, r), args).OfType<PairDef>()];
    /// <summary>The pair as this connection sees it; throws when there is none.</summary>
    internal static PairDef One(StoreConnection c, string p) => Pairs(c, SqlKey.OnePair, ("p", p)).Single();
    private static PairDef? Find(StoreConnection c, string p) => Pairs(c, SqlKey.OnePair, ("p", p)).SingleOrDefault();
    /// <summary>Writes the pair: its sync state to its row, its definition to the settings the write saves after its commit. A timed pause
    /// keeps its resume time with the state; only a pause with none is the user's standing choice.</summary>
    internal static void Save(StoreConnection c, PairDef pair)
    {
        var r = pair.Rules;
        var state = new PairRules([.. r.Exclusions.Where(e => e.Since != null).Select(e => new Exclusion(e.Path, Since: e.Since))], [], ResumeAt: r.Paused ? r.ResumeAt : null,
            FirstSyncs: r.FirstSyncs, Removals: r.Removals, FirstSynced: r.FirstSynced);
        c.Exec(SqlKey.SetState, ("p", pair.Id), ("v", JsonSerializer.Serialize(state, Json)));
        var definition = Definition(pair);
        if (!c.Settings.Pairs.TryGetValue(pair.Id, out var saved) || saved != definition) c.Settings = c.Settings.With(pair.Id, definition);
    }
    /// <summary>The pair's definition as the settings file holds it.</summary>
    internal static PairSettings Definition(PairDef pair) => new(pair.Name, pair.LocalRoot, pair.RemoteRoot, pair.Provider, pair.ConnectionId,
        [.. pair.Rules.Exclusions.Select(e => e with { Since = null })], pair.Rules.Ignores, pair.Rules.NewFilesOnlineOnly, pair.Rules.DropboxIcon,
        pair.Rules.Paused && pair.Rules.ResumeAt == null, pair.Rules.FixWindowsNames);
    internal static int Add(StoreConnection c, PairDef p)
    {
        var n = c.Exec(SqlKey.AddPair, ("id", p.Id), ("local_volume_serial", p.Roots?.VolumeSerial), ("local_root_file_id", p.Roots?.LocalRootFileId), ("remote_root_id", p.Roots?.RemoteRootId), ("remote_namespace_id", p.Roots?.RemoteNamespaceId), ("type", (int?)p.LocalDriveType), ("last_error", p.LastError));
        Save(c, p);
        return n;
    }
    // Changes a pair that may have been removed meanwhile; a removed one is left as it is.
    private Task Update(string pairId, Func<PairDef, PairDef> change, CancellationToken ct) => db.Write(c => { if (Find(c, pairId) is {} pair) Save(c, change(pair)); return 0; }, ct);
    public Task<IReadOnlyList<PairDef>> ListAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        return Task.FromResult<IReadOnlyList<PairDef>>(Pairs(c, SqlKey.ListPairs));
    }

    public ItemRow? Find(string pairId,string key) { using var c = db.Connect(); return c.Find(pairId,key); }
    public PairDef? Find(string id) { using var c = db.Connect(); return Find(c, id); }
    public async IAsyncEnumerable<PairDef> After(string after, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var settings = db.Settings;
        await foreach (var pair in db.Stream(SqlKey.PairsAfter, r => Pair(settings, r), [("after", after)], ct)) if (pair != null) yield return pair;
    }
    public Task AddAsync(PairDef pair, CancellationToken ct) => db.Write(c => Add(c, pair), ct);
    public Task RemoveAsync(string pairId, CancellationToken ct) => db.Write(c =>
    {
        var n = c.Exec(SqlKey.RemovePair, ("p", pairId));
        c.Settings = c.Settings.Without(pairId);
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
        var pair = One(c, p); var rules = pair.Rules;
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
            Save(c, pair with { Rules = next });
    }

    public Task SetRulesAsync(string pairId, PairRules rules, CancellationToken ct) => Update(pairId, pair => pair with { Rules = rules }, ct);
    public Task SetDropboxIconAsync(string pairId, bool dropbox, CancellationToken ct) => Update(pairId, pair => pair with { Rules = pair.Rules with { DropboxIcon = dropbox } }, ct);
    public Task SetPausedAsync(IEnumerable<string> pairIds, bool paused, CancellationToken ct, DateTimeOffset? resumeAt = null) => db.Write(c => pairIds.Sum(id => {
        var pair = One(c, id);
        Save(c, pair with { Rules = pair.Rules with { Paused = paused, ResumeAt = resumeAt } });
        if (!paused && pair.Rules is { Paused: true, ResumeAt: null } && pair.LastError == nameof(TextKey.PairNotSyncing))
            c.Exec(SqlKey.SetError, ("p", id), ("v", null));
        return 1;
    }), ct);
    public Task SetNameAsync(string pairId, string name, CancellationToken ct) => Update(pairId, pair => pair with { Name = name }, ct);
    public Task SetPairErrorAsync(string pairId, string? error, CancellationToken ct) => db.Write(c => c.Exec(SqlKey.SetError, ("p", pairId), ("v", error)), ct);
    public Task<bool> SeedDriveTypeAsync(string pairId, RootIds roots, DriveType type, CancellationToken ct) => db.Write(c =>
        c.Exec(SqlKey.SeedDriveType, ("p", pairId), ("serial", roots.VolumeSerial), ("local", roots.LocalRootFileId),
            ("remote", roots.RemoteRootId), ("ns", roots.RemoteNamespaceId), ("type", (int)type)) != 0, ct);
    public Task AcceptRootsAsync(PairDef target, RootIds roots, FirstSyncRange? first, CancellationToken ct) => db.Write(c =>
    {
        var pairId = target.Id; var stored = One(c, pairId);
        if (!stored.SameEndpoints(target))
        {
            // A new mapping has no observations from the old mapping.
            if (first is not { Path.Length: 0, Scanned: false }) throw new InvalidDataException(nameof(first));
            c.Exec(SqlKey.RemovePair, ("p", pairId));
            return Add(c, target with { Roots = roots, LastError = null, Rules = target.Rules with { FirstSyncs = [first], Removals = [], FirstSynced = false } });
        }
        if (first != null)
        {
            // A new whole-pair first sync; pending folder ranges keep their own choices.
            var rules = stored.Rules;
            ObservedStore.Scope(c, pairId);
            ClearNames(c, pairId, "");
            c.Exec(SqlKey.ResetPair, ("p", pairId));
            Save(c, stored with { Rules = rules with { FirstSyncs = [.. rules.FirstSyncs.Where(r => r.Path.Length != 0), first] } });
        }
        else if (stored.LastError == nameof(TextKey.FailDriveRestored)) c.Exec(SqlKey.ForgetLocalCursor, ("p", pairId));
        c.Exec(SqlKey.SetRoots, ("p", pairId), ("serial", roots.VolumeSerial), ("local", roots.LocalRootFileId), ("remote", roots.RemoteRootId), ("ns", roots.RemoteNamespaceId),
            ("type", (int?)(stored.Roots == roots ? stored.LocalDriveType : target.LocalDriveType)));
        return c.Exec(SqlKey.SetError, ("p", pairId), ("v", null));
    }, ct);
    public Task BeginFirstSyncAsync(string pairId, string rangeKey, CancellationToken ct) => db.Write(c =>
    {
        ObservedStore.Scope(c, pairId);
        return c.Exec(SqlKey.BeginNames, ("p", pairId), ("k", rangeKey));
    }, ct);
    public Task<bool> SettleAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
    {
        var pair = One(c, pairId); var rules = pair.Rules;
        var key = PathNames.Key(range.Path);
        ObservedStore.Scope(c, pairId);
        // A later Save may have replaced the range or added one inside it; either keeps it pending.
        if (!rules.FirstSyncs.Any(range.SameAction) || rules.FirstSyncs.Any(r => !r.SameAction(range) && (key.Length == 0 ? r.Path.Length != 0 : PathNames.IsUnderKey(PathNames.Key(r.Path), key)))
            || (long)c.Scalar(SqlKey.RangeDirty, ("p", pairId), ("k", key))! != 0) return false;
        ClearNames(c, pairId, key);
        Save(c, pair with { Rules = rules with { FirstSyncs = rules.FirstSyncs.Where(r => !r.SameAction(range)).ToArray(), FirstSynced = rules.FirstSynced || key.Length == 0 } });
        DropFinished(c);
        return true;
    }, ct);
    /// <summary>Records that a range's Repair completed, unless a later Save replaced the range.</summary>
    public Task MarkScannedAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
    {
        var pair = One(c, pairId); var rules = pair.Rules;
        if (!rules.FirstSyncs.Any(range.SameAction)) return 0;
        Save(c, pair with { Rules = rules with { FirstSyncs = rules.FirstSyncs.Select(r => r.SameAction(range) ? r with { Scanned = true } : r).ToArray() } });
        return 1;
    }, ct);
    private static void ClearNames(StoreConnection c, string p, string key)
    {
        if ((long)c.Scalar(SqlKey.DeletedTable)! != 0)
            c.Exec(SqlKey.ClearNames, ("p", p), ("k", key));
    }

    public async IAsyncEnumerable<Notice> NoticesAsync(string? pairId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool ignored = false, string? after = null, string? reason = null, string? search = null)
    {
        using var c = db.Connect();
        var pairs = pairId == null ? Pairs(c, SqlKey.ListPairs) : Pairs(c, SqlKey.OnePair, ("p", pairId));
        var find = search == null ? null : PathNames.Key(search);
        foreach (var pair in pairs)
        {
            var scope = new PathScope(pair);
            // Derived, not stored: a one-side folder whose emptied side holds something, merged in the stored key order for paging.
            var derived = new Queue<Notice>(ignored ? [] : Appeared(c, pair).Where(n => (after == null || KeyOrder(PathNames.Key(n.Path!), after) > 0)
                && (reason == null || n.Error == reason) && (find == null || PathNames.Key(n.Path!).Contains(find, StringComparison.Ordinal)))
                .OrderBy(n => PathNames.Key(n.Path!), Comparer<string>.Create(KeyOrder)));
            var stored = reason == null ? db.Stream(ignored ? SqlKey.IgnoredNotices : SqlKey.Notices, ReadNotice, [("p", pair.Id),("after",after),("search",find)], ct)
                : db.Stream(SqlKey.NoticeReasonPage, ReadNotice, [("p", pair.Id), ("ignored", ignored), ("reason", reason), ("after", after), ("search", find)], ct);
            await foreach (var notice in stored)
            {
                if (notice.Path != null && scope.HidesKey(Side.Local, PathNames.Key(notice.Path))) continue;
                while (notice.Path != null && derived.TryPeek(out var next) && KeyOrder(PathNames.Key(next.Path!), PathNames.Key(notice.Path)) <= 0) yield return derived.Dequeue();
                yield return !ignored && notice is { Error: nameof(TextKey.RecycleUnavailable), Argument: not null, Path: {} path }
                    ? notice with { Item = c.Find(pair.Id, PathNames.Key(path)) } : notice;
            }
            while (derived.TryDequeue(out var rest)) yield return rest;
        }
    }
    /// <summary>Notices per reason from the reason index, hiding the same rows the listing hides and matching search as the listing does;
    /// derived reasons count their rows.</summary>
    public async Task<IReadOnlyDictionary<string, long>?> NoticeCountsAsync(string pairId, bool ignored, CancellationToken ct, string? search = null)
    {
        var find = search == null ? null : PathNames.Key(search);
        using var c = db.Connect();
        if (Find(c, pairId) is not {} pair) return null;
        var scope = new PathScope(pair);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        await foreach (var (reason, key) in db.Stream(SqlKey.NoticeCounts, r => (r.GetString(0), r.GetString(1)), [("p", pair.Id), ("ignored", ignored), ("search", find)], ct))
            if (!scope.HidesKey(Side.Local, key)) counts[reason] = counts.GetValueOrDefault(reason) + 1;
        if (!ignored) foreach (var n in Appeared(c, pair).Where(n => find == null || PathNames.Key(n.Path!).Contains(find, StringComparison.Ordinal))) counts[n.Error] = counts.GetValueOrDefault(n.Error) + 1;
        return counts;
    }
    // SQLite orders keys by their UTF-8 bytes, which is code-point order. UTF-16 ordinal order differs only where a surrogate meets a
    // unit from U+E000 up, so those units are moved to their code-point places before the one comparison.
    private static int KeyOrder(string a, string b)
    {
        var i = a.AsSpan().CommonPrefixLength(b.AsSpan());
        if (i == a.Length || i == b.Length) return a.Length.CompareTo(b.Length);
        // The Unicode Standard, ch. 3, D71 and D73: surrogate code units are U+D800..U+DFFF; U+E000..U+FFFF are the units above them.
        const char FirstSurrogate = '\uD800', AboveSurrogates = '\uE000';
        // Units from U+E000 drop by the surrogate count and surrogates rise by the count of units from U+E000, swapping the two blocks.
        const int Surrogates = AboveSurrogates - FirstSurrogate, UnitsAbove = char.MaxValue + 1 - AboveSurrogates;
        static int Unit(char u) => u >= AboveSurrogates ? u - Surrogates : u >= FirstSurrogate ? u + UnitsAbove : u;
        return Unit(a[i]).CompareTo(Unit(b[i]));
    }
    private static IEnumerable<Notice> Appeared(StoreConnection c, PairDef pair)
    {
        foreach (var rule in pair.Rules.Exclusions)
            if (rule.Kept != Kept.Both && c.Find(pair.Id, PathNames.Key(rule.Path)) is { } root && rule.AppearanceReason(root) is {} reason)
                yield return new(pair.Id, rule.Path, reason, null, 0, 0, root);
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
    public T Lookup<T>(string pairId, Func<Func<string, ItemRow?>, Func<string, ItemRow?>, Action<IEnumerable<string>>, T> read)
    {
        using var c = db.Connect();
        var (find, visible, load) = Lookup(c, pairId);
        return read(find, visible, load);
    }
    private static (Func<string, ItemRow?> Find, Func<string, ItemRow?> Visible, Action<IEnumerable<string>> Load) Lookup(StoreConnection c, string pairId)
    {
        Dictionary<string, (ItemRow? Row, bool Visible)>? rows = null;
        void Load(IEnumerable<string> keys)
        {
            // The snapshot is one read transaction: every key the preview reads from here on, loaded now or later, sees the same commit.
            c.Transaction ??= c.Connection.BeginTransaction(deferred: true);
            rows ??= new(StringComparer.Ordinal);
            var asked = keys.Where(k => !rows.ContainsKey(k)).Distinct(StringComparer.Ordinal).ToArray();
            if (asked.Length == 0) return;
            foreach (var key in asked) rows[key] = (null, false);
            foreach (var (row, visible) in c.Rows(SqlKey.ReadRows, r => (StoreConnection.Row(r), r.GetBoolean(r.GetOrdinal("visible"))), ("p", pairId), ("keys", JsonSerializer.Serialize(asked))))
                rows[row.Key] = (row, visible);
        }
        (ItemRow? Row, bool Visible) Snapshot(string key)
        {
            if (rows!.TryGetValue(key, out var hit)) return hit;
            Load([key]);
            return rows[key];
        }
        return (key => rows == null ? c.Find(pairId, key) : Snapshot(key).Row,
            path => rows == null ? VisibleNotice(c, pairId, path) : Snapshot(PathNames.Key(path)) is (var row, true) ? row : null, Load);
    }
    // Read the current rules and observation in the same transaction as the held-handle effect.
    public Task<bool> WithVisibleNoticeAsync(string pairId, string path, Action<PairDef, ItemRow> action, CancellationToken ct) => db.Write(c =>
    {
        if (VisibleNotice(c, pairId, path) is not {} row) return false;
        action(One(c, pairId), row);
        return true;
    }, ct);
    /// <summary>One Save: plan reads the pair and rows in the transaction and returns the new rules and the range effects; all are written together.</summary>
    public Task<T> SaveRulesAsync<T>(string pairId, IEnumerable<string>? noticeKeys, Func<PairDef, Func<string, ItemRow?>, Func<string, ItemRow?>, (PairRules Rules, IReadOnlyList<RangeEffect> Effects, T Result)> plan, CancellationToken ct) => db.Write(c =>
    {
        var pair = One(c, pairId);
        var (find, visible, load) = Lookup(c, pairId);
        if (noticeKeys != null) load(noticeKeys);
        var (rules, effects, result) = plan(pair, find, visible);
        Save(c, pair with { Rules = rules });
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
        var pair = One(c, pairId); var rules = pair.Rules;
        if (!rules.Removals.Contains(removal)) return 0;
        var key = PathNames.Key(removal.Path);
        Save(c, pair with { Rules = rules with { Removals = rules.Removals.Where(r => r != removal).ToArray() } });
        BaseStore.ClearBase(c, pairId, key, true);
        return notice == null ? 0 : c.Exec(SqlKey.SetNotice, ("p", pairId), ("k", key), ("note", notice));
    }, ct);
    /// <summary>Makes every visible names notice of the pair due, so its next decision records it again for the automatic rename.</summary>
    public Task NameNoticesDueAsync(string pairId, CancellationToken ct) => db.Write(c => c.Exec(SqlKey.NameNoticesDue, ("p", pairId), ("reason", nameof(TextKey.FailNameForbidden))), ct);
    public Task<bool> IgnoreAsync(string pairId, string path, CancellationToken ct, bool hidden = true, string? notice = null) => db.Write(c => c.Exec(SqlKey.Ignore, ("p", pairId), ("k", PathNames.Key(path)), ("hidden", hidden), ("notice", notice), ("wasIgnored", !hidden)) > 0, ct);
}
