using System.Text.Json;

namespace SyncShark.Core.Store;

// One IPairStore implementation: each member is a short transaction over the pair's rows, so a split would divide one store contract.
internal sealed class PairStore(Db db) : IPairStore
{
    private const int FilesColumn = 0, BytesColumn = 1, ToPcColumn = 0, ToDropboxColumn = 1;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static List<PairDef> Pairs(StoreConnection c, SqlKey key, params (string, object?)[] args) => [.. c.Rows(key, r => PairSettings.Read(c.Settings, r), args).OfType<PairDef>()];
    /// <summary>The pair as this connection sees it; throws when there is none.</summary>
    internal static PairDef One(StoreConnection c, string p) => Find(c, p) ?? throw new KeyNotFoundException(Text.Get(TextKey.PairUnknown, (TextArg.Pair, p)));
    private static PairDef? Find(StoreConnection c, string p) => Pairs(c, SqlKey.OnePair, ("p", p)).SingleOrDefault();
    /// <summary>Writes the pair: its sync state to its row, its definition to the settings the write saves with its commit. A timed pause
    /// keeps its resume time with the state; only a pause with none is the user's standing choice.</summary>
    internal static void Save(StoreConnection c, PairDef pair, PendingRepair? owed = null)
    {
        var r = pair.Rules;
        var state = new PairRules([.. r.Exclusions.Where(e => e.Since != null).Select(e => new Exclusion(e.Path, Since: e.Since))], [], ResumeAt: r.Paused ? r.ResumeAt : null,
            FirstSyncs: r.FirstSyncs, Removals: r.Removals, FirstSynced: r.FirstSynced);
        var definition = PairSettings.Definition(pair);
        if (!c.Settings.Pairs.TryGetValue(pair.Id, out var saved) || saved != definition) c.Settings = c.Settings.With(pair.Id, definition);
        c.Exec(SqlKey.SetState, ("p", pair.Id), ("v", JsonSerializer.Serialize(state, Json)), ("owed", owed == null ? null : JsonSerializer.Serialize(owed, Json)));
    }
    internal static int Add(StoreConnection c, PairDef p)
    {
        var n = c.Exec(SqlKey.AddPair, ("id", p.Id), ("local_volume_serial", p.Roots?.VolumeSerial), ("local_root_file_id", p.Roots?.LocalRootFileId), ("remote_root_id", p.Roots?.RemoteRootId), ("remote_namespace_id", p.Roots?.RemoteNamespaceId), ("type", (int?)p.LocalDriveType), ("last_error", p.LastError));
        // A definition whose database was lost gives way to the pair that takes its folders again.
        foreach (var left in c.Settings.Pairs.Where(d => d.Key != p.Id && d.Value.Pair(d.Key, new([], [])).SameEndpoints(p) && Find(c, d.Key) == null)) c.Settings = c.Settings.Without(left.Key);
        Save(c, p);
        return n;
    }
    // Changes a pair that may have been removed meanwhile; a removed one is left as it is.
    private Task Update(string pairId, Func<PairDef, PairDef?> change, CancellationToken ct, Func<PairDef, PendingRepair?>? pending = null, Action<PendingRepair?>? publish = null) => db.Write(c => {
        if (Find(c, pairId) is not {} pair || change(pair) is not {} next) return null;
        var owed = pending?.Invoke(next);
        Save(c, next, owed);
        if (!pair.Rules.FixesNames(c.Settings.FixWindowsNames) && next.Rules.FixesNames(c.Settings.FixWindowsNames)) NameNoticesDue(c, pairId);
        return owed;
    }, ct, publish);
    public Task<IReadOnlyList<PairDef>> ListAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        return Task.FromResult<IReadOnlyList<PairDef>>(Pairs(c, SqlKey.ListPairs));
    }

    public ItemRow? Find(string pairId,string key) { using var c = db.Connect(); return c.Find(pairId,key); }
    public PairDef? Find(string id) { using var c = db.Connect(); return Find(c, id); }
    public PendingRepair? RepairOwed(string pairId) {
        using var c = db.Connect();
        return c.Scalar(SqlKey.RepairOwed, ("p", pairId)) is string value ? JsonSerializer.Deserialize<PendingRepair>(value, Json) : null;
    }
    public Task<PendingRepair?> SetRepairOwedAsync(string pairId, Func<PendingRepair?> pending, bool clear, CancellationToken ct, Action<PendingRepair?>? take = null) => db.Write(c => {
        var request = pending();
        if (clear == (request == null)) c.Exec(SqlKey.SetRepairOwed, ("p", pairId), ("v", request == null ? null : JsonSerializer.Serialize(request, Json)));
        return request;
    }, ct, take);
    public async IAsyncEnumerable<PairDef> After(string after, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var settings = db.Settings;
        await foreach (var pair in db.Stream(SqlKey.PairsAfter, r => PairSettings.Read(settings, r), [("after", after)], ct)) if (pair != null) yield return pair;
    }
    public Task AddAsync(PairDef pair, CancellationToken ct, IEnumerable<string>? invalidate = null) => db.Write(c => {
        ForgetCursors(c, invalidate);
        return Add(c, pair);
    }, ct);
    private static void ForgetCursors(StoreConnection c, IEnumerable<string>? invalidate)
    {
        foreach (var id in invalidate ?? []) c.Exec(SqlKey.ForgetLocalCursor, ("p", id));
    }
    public Task RemoveAsync(string pairId, CancellationToken ct, IEnumerable<string>? invalidate = null) => db.Write(c =>
    {
        ForgetCursors(c, invalidate);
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

    internal static void MoveExclusions(StoreConnection c, string p, string from, string to, bool copy = false) => MoveExclusions(c, p, [(from, to, copy)]);
    /// <summary>Lets the rules follow these moves; false when none of them did.</summary>
    internal static bool MoveExclusions(StoreConnection c, string p, IEnumerable<(string From, string To, bool Copy)> renames)
    {
        var places = renames.Select(m => (Key: PathNames.Key(m.From), From: PathNames.Composed(m.From), To: PathNames.Composed(m.To), m.Copy)).ToArray();
        var pair = One(c, p);
        if (pair.Rules.FollowMoves(places) is not {} next) return false;
        var moves = places.Where(m => m.Key != PathNames.Key(m.To)).ToArray();
        (c.SettingsSources ??= []).UnionWith(moves.Select(m => (p, m.Key)));
        Save(c, pair with { Rules = next });
        // What is left out shows no reason why it cannot be read; the row at its new name can have been stored with one before the rule came.
        using (var clear = c.Cmd(SqlKey.ClearUnread, ("p", p), ("keys", JsonSerializer.Serialize(next.Exclusions.Except(pair.Rules.Exclusions).Select(e => PathNames.Key(e.Path))))))
        {
            ObservedStore.BindUnreadKeys(clear, Side.Local);
            clear.ExecuteNonQuery();
        }
        foreach (var m in moves)
            if (c.Find(p, m.Key)?.LastError == nameof(TextKey.SettingsSaveFailed)) c.Exec(SqlKey.ClearNotice, ("p", p), ("k", m.Key));
        return true;
    }

    public Task SetRulesAsync(string pairId, Func<PairRules, PairRules> edit, CancellationToken ct, Func<PairDef, PendingRepair?>? pending = null, Action<PendingRepair?>? publish = null) =>
        Update(pairId, pair => {
            var next = pair with { Rules = edit(pair.Rules) };
            return PairDef.SameValues(pair, next) ? null : next;
        }, ct, pending, publish);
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
    public Task<bool> TrySetPairErrorAsync(string pairId, string? expected, string? error, CancellationToken ct) => db.Write(c =>
        c.Exec(SqlKey.TrySetError, ("p", pairId), ("expected", expected), ("v", error)) != 0, ct);
    public Task<bool> SeedDriveTypeAsync(string pairId, RootIds roots, DriveType type, CancellationToken ct) => db.Write(c =>
        c.Exec(SqlKey.SeedDriveType, ("p", pairId), ("serial", roots.VolumeSerial), ("local", roots.LocalRootFileId),
            ("remote", roots.RemoteRootId), ("ns", roots.RemoteNamespaceId), ("type", (int)type)) != 0, ct);
    public Task AcceptRootsAsync(PairDef target, RootIds roots, FirstSyncRange? first, CancellationToken ct, IEnumerable<string>? invalidate = null) => db.Write(c =>
    {
        ForgetCursors(c, invalidate);
        var pairId = target.Id; var stored = One(c, pairId);
        if (!stored.SameEndpoints(target))
        {
            // A new mapping has no observations from the old mapping.
            if (first is not { Path.Length: 0, Scanned: false }) throw new InvalidDataException(nameof(first));
            c.Exec(SqlKey.RemovePair, ("p", pairId));
            // A started removal names a copy in the old folders; one that has not started belongs to the new ones.
            return Add(c, target with { Roots = roots, LastError = null, Rules = target.Rules with { FirstSyncs = [first], Removals = [.. target.Rules.Removals.Where(r => !r.Started)], FirstSynced = false } });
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
        SetRoots(c, pairId, roots, stored.Roots == roots ? stored.LocalDriveType : target.LocalDriveType);
        return c.Exec(SqlKey.SetError, ("p", pairId), ("v", null));
    }, ct);
    internal static void SetRoots(StoreConnection c, string pairId, RootIds roots, DriveType? type) =>
        c.Exec(SqlKey.SetRoots, ("p", pairId), ("serial", roots.VolumeSerial), ("local", roots.LocalRootFileId),
            ("remote", roots.RemoteRootId), ("ns", roots.RemoteNamespaceId), ("type", (int?)type));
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
    /// <summary>Records that a range's Repair completed, unless a later Save replaced the range. What happens in it from now on is an ordinary change.</summary>
    public Task MarkScannedAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
    {
        var pair = One(c, pairId); var rules = pair.Rules;
        if (rules.FirstSyncs.FirstOrDefault(range.SameAction) is not { } saved) return 0;
        Save(c, pair with { Rules = rules with { FirstSyncs = rules.FirstSyncs.Select(r => r.SameAction(range) ? r with { Scanned = true } : r).ToArray() } });
        ObservedStore.Scope(c, pair);
        BaseStore.ScannedBase(c, pairId, PathNames.Key(range.Path), first: !saved.Scanned);
        return 1;
    }, ct);
    /// <summary>Counts a skipped scan on the row of a range's unread folder, unless a later Save replaced the range. The row has no next try: it
    /// waits for a change or a Retry.</summary>
    public Task MarkSkippedAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
        One(c, pairId).Rules.FirstSyncs.Any(range.SameAction) ? c.Exec(SqlKey.SkippedRange, ("p", pairId), ("k", PathNames.Key(range.Path))) : 0, ct);
    private static void ClearNames(StoreConnection c, string p, string key)
    {
        if ((long)c.Scalar(SqlKey.DeletedTable)! != 0)
            c.Exec(SqlKey.ClearNames, ("p", p), ("k", key));
    }

    public async IAsyncEnumerable<Notice> NoticesAsync(string pairId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool ignored = false, string? after = null, string? reason = null, string? search = null)
    {
        using var c = db.Connect();
        if (Find(c, pairId) is not {} pair) yield break;
        var find = search == null ? null : PathNames.Key(search);
        var scope = new PathScope(pair);
        // Derived, not stored: a one-side folder whose emptied side holds something, merged in the stored key order for paging.
        var derived = new Queue<Notice>(ignored ? [] : c.Appeared(pair).Where(n => (after == null || StoreConnection.KeyOrder(PathNames.Key(n.Path!), after) > 0)
            && (reason == null || n.Error == reason) && (find == null || PathNames.Key(n.Path!).Contains(find, StringComparison.Ordinal)))
            .OrderBy(n => PathNames.Key(n.Path!), Comparer<string>.Create(StoreConnection.KeyOrder)));
        var stored = reason == null ? db.Stream(ignored ? SqlKey.IgnoredNotices : SqlKey.Notices, StoreConnection.ReadNotice, [("p", pair.Id),("after",after),("search",find)], ct)
            : db.Stream(SqlKey.NoticeReasonPage, StoreConnection.ReadNotice, [("p", pair.Id), ("ignored", ignored), ("reason", reason), ("after", after), ("search", find)], ct);
        await foreach (var notice in stored)
        {
            if (notice.Error != nameof(TextKey.MutedItem) && notice.Path != null && scope.HidesKey(Side.Local, PathNames.Key(notice.Path))) continue;
            while (notice.Path != null && derived.TryPeek(out var next) && StoreConnection.KeyOrder(PathNames.Key(next.Path!), PathNames.Key(notice.Path)) <= 0) yield return derived.Dequeue();
            yield return !ignored && notice is { Error: nameof(TextKey.RecycleUnavailable), Argument: not null, Path: {} path }
                ? notice with { Item = c.Find(pair.Id, PathNames.Key(path)) } : notice;
        }
        while (derived.TryDequeue(out var rest)) yield return rest;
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
            if (reason == nameof(TextKey.MutedItem) || !scope.HidesKey(Side.Local, key)) counts[reason] = counts.GetValueOrDefault(reason) + 1;
        if (!ignored) foreach (var n in c.Appeared(pair).Where(n => find == null || PathNames.Key(n.Path!).Contains(find, StringComparison.Ordinal))) counts[n.Error] = counts.GetValueOrDefault(n.Error) + 1;
        return counts;
    }
    public Task<(bool Found, ItemRow? Unread)> RetryAsync(string pairId, string path, CancellationToken ct, string? notice = null) =>
        db.Write(c => { PathScope? scope = null; return Retry(c, pairId, PathNames.Key(path), notice, ref scope); }, ct);
    private static (bool Found, ItemRow? Unread) Retry(StoreConnection c, string pairId, string key, string? notice, ref PathScope? scope)
    {
        int Due(string name, string? reason) => c.Exec(SqlKey.Retry, ("p", pairId), ("k", name), ("notice", reason), ("wasIgnored", false));
        if (Due(key, notice) == 0) return (false, null);
        var row = c.Find(pairId, key);
        // The new name of a waiting move waits for its old name, so a Retry there is a Retry of the move; one transaction builds the rules once.
        if (row is { Base: null } arrival && (arrival.Local is { FileId: not 0 } || arrival.Remote is { Id.Length: > 0 }))
            foreach (var move in DueBatch.Match(c, pairId, [arrival], long.MaxValue, default, scope ??= ObservedStore.Scope(c, pairId))) Due(move.From.Key, null);
        return (true, row is { Unread: true } ? row : null);
    }
    public ItemRow? VisibleNotice(string pairId, string path)
    {
        using var c = db.Connect();
        return c.VisibleNotice(pairId, path);
    }
    public T Lookup<T>(string pairId, Func<Func<string, ItemRow?>, Func<string, ItemRow?>, Action<IEnumerable<string>>, T> read)
    {
        using var c = db.Connect();
        var (find, visible, load) = c.Lookup(pairId);
        return read(find, visible, load);
    }
    // Read the current rules and observation in the same transaction as the held-handle effect.
    public Task<bool> WithVisibleNoticeAsync(string pairId, string path, Action<PairDef, ItemRow> action, CancellationToken ct) => db.Write(c =>
    {
        if (c.VisibleNotice(pairId, path) is not {} row) return false;
        action(One(c, pairId), row);
        return true;
    }, ct);
    /// <summary>One Save: plan reads the pair and rows in the transaction and returns the new rules and the range effects; all are written together.</summary>
    public Task<T> SaveRulesAsync<T>(string pairId, IEnumerable<string>? noticeKeys, Func<PairDef, Func<string, ItemRow?>, Func<string, ItemRow?>, (PairRules Rules, IReadOnlyList<RangeEffect> Effects, T Result)> plan, CancellationToken ct) => db.Write(c =>
    {
        var pair = One(c, pairId);
        var (find, visible, load) = c.Lookup(pairId);
        if (noticeKeys != null) load(noticeKeys);
        var (rules, effects, result) = plan(pair, find, visible);
        var next = pair with { Rules = rules };
        Save(c, next);
        // A rule's own root is never decided again, so a note left on it by the old state would never clear.
        foreach (var e in rules.Exclusions.Except(pair.Rules.Exclusions)) c.Exec(SqlKey.ClearNotice, ("p", pairId), ("k", PathNames.Key(e.Path)));
        PathScope? scope = null;
        // The records of a removal that has started tell what may still go, until it has finished.
        var removing = new PrefixSet();
        foreach (var removal in rules.Removals.Where(r => r.Started)) removing.Add(PathNames.Key(removal.Path));
        foreach (var effect in effects)
        {
            // A folder that syncs again clears only its own records: what stays left out in it, and what syncs again with choices of its own, keeps them.
            if (effect.MarkDue) scope ??= new(next);
            var range = effect.MarkDue ? scope!.Range(effect.Key) : null;
            if (effect.Clear != BaseClear.None) BaseStore.ClearBase(c, pairId, effect.Key, effect.Clear == BaseClear.All,
                key => removing.Covers(key) || effect.MarkDue && (scope!.CoversKey(Side.Remote, key) || scope.Range(key) != range));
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
    public IReadOnlyList<(long ToPc, long ToDropbox)> Waits(PairDef pair, IEnumerable<string> keys)
    {
        using var c = db.Connect();
        ObservedStore.Scope(c, pair);
        return [.. keys.Select(key => c.Rows(SqlKey.RangeWaits, r => (r.GetInt64(ToPcColumn), r.GetInt64(ToDropboxColumn)), ("p", pair.Id), ("k", key)).Single())];
    }
    public IReadOnlySet<string> StillToSync(string pairId, IReadOnlyCollection<string> keys)
    {
        using var c = db.Connect();
        var pair = One(c, pairId);
        var scope = ObservedStore.Scope(c, pair);
        // An ignored folder's first sync is never scanned, so nothing waits for it.
        var unseen = new PrefixSet();
        foreach (var range in pair.Rules.FirstSyncs.Where(r => !r.Scanned && !scope.Ignores(r.Path, true))) unseen.Add(PathNames.Key(range.Path));
        var waits = keys.Where(key => unseen.ResponsibilityOverlaps(key, true)).ToHashSet(StringComparer.Ordinal);
        if (waits.Count == keys.Count) return waits;
        var asked = keys.ToHashSet(StringComparer.Ordinal);
        c.Connection.CreateFunction<string, string?>("asked_folder", key => asked.Contains(key) ? key : PathNames.Ancestors(key).FirstOrDefault(asked.Contains), isDeterministic: true);
        foreach (var hit in c.Rows(SqlKey.StillToSync, r => (string)r["folder"], ("p", pairId)))
            waits.UnionWith(PathNames.Ancestors(hit).Prepend(hit).Where(asked.Contains));
        return waits;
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
    internal static int NameNoticesDue(StoreConnection c, string pairId) =>
        c.Exec(SqlKey.NameNoticesDue, ("p", pairId), ("reason", nameof(TextKey.FailNameForbidden)));
    public Task<bool> IgnoreAsync(string pairId, string path, CancellationToken ct, bool hidden = true, string? notice = null, bool mute = false) =>
        db.Write(c => Ignore(c, pairId, path, hidden, notice, null, mute), ct);
    private static bool Ignore(StoreConnection c, string pairId, string path, bool hidden, string? notice, Notice? listed, bool mute = false)
    {
        if (mute || !hidden && notice == nameof(TextKey.MutedItem))
            return c.Exec(SqlKey.MuteNotices, ("p", pairId), ("k", PathNames.Key(path)), ("mute", mute)) > 0;
        // A character group depends on the refused target, which can change without changing the reason or key.
        var note = listed == null ? null : SavedNotice.Of(listed.Error, listed.Argument);
        return c.Exec(SqlKey.Ignore, ("p", pairId), ("k", PathNames.Key(path)), ("hidden", hidden), ("notice", notice),
            ("wasIgnored", !hidden), ("listedNote", note), ("listedPath", listed?.Path)) > 0;
    }
    /// <summary>Commits one notice page together and reports which rows still match their selection.</summary>
    public Task<(bool Found, ItemRow? Unread)[]> ApplyNoticesAsync(string pairId, IReadOnlyList<Notice> rows, bool? ignored, bool byCharacter, CancellationToken ct) => db.Write(c =>
    {
        var done = new (bool Found, ItemRow? Unread)[rows.Count]; int index = 0; PathScope? scope = null;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var path = PathNames.NormalizeInventoryPath(row.Path!);
            done[index++] = ignored is {} hidden ? (Ignore(c, pairId, path, hidden, row.Error, byCharacter ? row : null), null)
                : Retry(c, pairId, PathNames.Key(path), row.Error, ref scope);
        }
        return done;
    }, ct);
}
