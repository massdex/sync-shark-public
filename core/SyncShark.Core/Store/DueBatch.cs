using Microsoft.Data.Sqlite;

namespace SyncShark.Core.Store;

/// <summary>The next items due for a decision, with the moves found among them and the rules they are decided by.</summary>
public sealed record DueBatch(IReadOnlyList<ItemRow> Rows, IReadOnlyList<MoveMatch> Moves, PairDef Pair, PathScope Scope)
{
    /// <summary>When nothing is due: the file of the next try, unless another item has a next try too.</summary>
    internal string? WaitingFile { get; private init; }
    /// <summary>What a turn can hold until the PC's side was read up to its end: both names of each move, and every row but a file on the PC with no folder of its name and no other capitals in Dropbox.
    /// The actor holds nothing else; a row that it held and that is missing here would wait for ever.</summary>
    internal HashSet<ItemRow> MayWait => [.. Rows.Where(r => r is not { Local.IsFolder: false, Remote: not { IsFolder: true } } || r is { LocalName: { } here, RemoteName: { } there } && here != there), .. Moves.SelectMany(m => new[] { m.From, m.To })];
    internal static bool Covered(Db db, PairDef pair, MoveMatch move, CancellationToken ct) => Proof(db, pair, move, ct, (c, args) => c.Scalar(SqlKey.MoveGap, args) == null);
    /// <summary>Whether a folder renamed on this device takes along what Dropbox added or edited in it, and then whether a file with visible
    /// notices was edited. Null when something there would be hidden or taken for deleted, or the look failed.</summary>
    internal static bool? Carries(Db db, PairDef pair, MoveMatch move, CancellationToken ct) => Proof(db, pair, move, ct, (c, args) =>
        c.Rows(SqlKey.MoveChanges, r => StoreConnection.Num(r, "hidden") is 0L ? StoreConnection.Num(r, "edited") is 1L : (bool?)null, [.. args, ("export", RemoteFacts.NonDownloadable)]).Single());
    private static T? Proof<T>(Db db, PairDef pair, MoveMatch move, CancellationToken ct, Func<StoreConnection, (string, object?)[], T> ask, [System.Runtime.CompilerServices.CallerMemberName] string asked = "")
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var c = db.Connect();
            ObservedStore.Scope(c, pair);
            return ask(c, [("p", pair.Id), ("k", move.From.Key), ("to", move.To.Key)]);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (e is Microsoft.Data.Sqlite.SqliteException or InsufficientSpaceException || LocalErrors.IsFileFailure(e)))
        {
            db.Log.Result(asked, e.GetType().Name, move.From.Path, pair.Id, e);
            return default;
        } // Unproven coverage leaves ordinary sync in charge.
    }

    internal static (DueBatch Batch, long? NextDueMs) Read(Db db, string pairId, long nowMs, int limit, CancellationToken ct) =>
        db.Read(c =>
        {
            ct.ThrowIfCancellationRequested();
            var pair = PairStore.One(c, pairId);
            var scope = ObservedStore.Scope(c, pair);
            var (selected, candidates) = ReadCandidates(c, pair, nowMs, limit);
            var moves = Match(c, pair.Id, candidates, nowMs, ct, scope, row => selected.TryAdd(row.Key, row));
            var (due, file) = selected.Count == 0 ? NextDue(c, pairId, nowMs) : default;
            return (new DueBatch(selected.Values.ToArray(), moves, pair, scope) { WaitingFile = file }, due);
        }, ct);

    // Pin the snapshot at the turn boundary: effects advance the card before their group is committed.
    internal static async Task<long> CountWaiting(Db db, PairDef pair, long now, CancellationToken ct)
    {
        using var c = db.Connect();
        using var snapshot = c.Connection.BeginTransaction(deferred: true);
        c.Transaction = snapshot;
        c.Scalar(SqlKey.SettingsSaveTimestamp);
        return await Task.Run(() =>
        {
            ObservedStore.Scope(c, pair);
            using var stop = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Connection.Handle!));
            ct.ThrowIfCancellationRequested();
            return (long)c.Scalar(SqlKey.WaitingCount, ("p", pair.Id), ("now", now))!;
        }, ct);
    }

    // The earliest next try, and its file when no other item has one: beside one min(), SQLite reads a column from the row of the minimum
    // (sqlite.org/lang_select.html, bare columns). Any other item counts, also one that is held or excluded: asking whether it could run
    // would read every row behind the first.
    internal static (long? DueMs, string? File) NextDue(StoreConnection c, string pairId, long after) =>
        c.Rows(SqlKey.NextDue, r => (StoreConnection.Num(r, "next_try"), StoreConnection.Str(r, "file")), ("p", pairId), ("after", after)).Single();

    // Both names of a refused or waiting move have the old name's next try, with everything below them; a later change comes due and
    // PlanMoves gives it that time again. A folder refused for its new name has no next try: what is below its old name goes on syncing.
    internal static Task Wait(Db db, string pairId, MoveMatch move, bool waits, CancellationToken ct) => db.Write(c => Wait(c, pairId, move.From.Key, move.To.Key, waits), ct);
    internal static int Wait(StoreConnection c, string pairId, string from, string to, bool waits = true) =>
        new[] { from, to }.Sum(key => c.Exec(waits ? SqlKey.MoveWaits : SqlKey.MoveWaitEnds, ("p", pairId), ("k", key), ("from", from)));

    // Only an item of the same kind can be the one that left: a phone gives the number of a deleted file to the next file or folder it makes.
    // A deadline never hides an arrival: a departure decided without it would read as a deletion.
    // An arrival whose wait is over, because its old name is due or taken by another item, or it is no longer the only new name, goes to ended.
    internal static List<MoveMatch> Match(StoreConnection c, string pairId, IEnumerable<ItemRow> candidates, long nowMs, CancellationToken ct, PathScope scope, Action<ItemRow>? ended = null)
    {
        var moves = new List<MoveMatch>();
        var seen = new HashSet<(Side, object, bool)>();
        SqliteCommand? localArrival = null, localSource = null, remoteArrival = null, remoteSource = null;
        SqliteCommand Look(ref SqliteCommand? command, SqlKey key) => command ??= c.Cmd(key, ("p", pairId), ("now", nowMs), ("id", null), ("folder", null));
        try
        {
            void Join(Side side, object? id, bool folder, bool departed)
            {
                ct.ThrowIfCancellationRequested();
                if (id is null or 0L or "" || !seen.Add((side, id, folder))) return;
                List<(ItemRow Row, bool Waits)> Arrivals()
                {
                    SqliteCommand newNames;
                    if (side == Side.Local) newNames = Look(ref localArrival, SqlKey.DueLocalArrival);
                    else newNames = Look(ref remoteArrival, SqlKey.DueRemoteArrival);
                    return c.Rows(newNames, r => (StoreConnection.Row(r), StoreConnection.Num(r, "waits") == 1), ("id", id), ("folder", folder));
                }
                var arrivals = departed ? Arrivals() : null;
                if (arrivals is { Count: 0 }) return;
                SqliteCommand oldNames;
                if (side == Side.Local) oldNames = Look(ref localSource, SqlKey.MoveLocal);
                else oldNames = Look(ref remoteSource, SqlKey.MoveRemote);
                var sources = c.Rows(oldNames, r => (Row: StoreConnection.Row(r), Due: StoreConnection.Num(r, "next_try") <= nowMs, Only: StoreConnection.Num(r, "only_name") == 1), ("id", id), ("folder", folder));
                if (sources.Count == 0 && !departed) return;
                arrivals ??= Arrivals();
                var waits = false;
                // Until its folder was scanned an item is decided by that first sync, never moved there or from there.
                if (sources is [var source] && source.Only && arrivals is [var arrival] && scope.Range(source.Row.Key) is not { Scanned: false } && scope.Range(arrival.Row.Key) is not { Scanned: false })
                {
                    // A name refused as unusable waits only for that name; another new name is tried at once.
                    waits = !source.Due && (source.Row.LastError?.StartsWith(Forbidden, StringComparison.Ordinal) != true || source.Row.LastError == Forbidden + arrival.Row.Path);
                    moves.Add(new(source.Row, arrival.Row, side, waits));
                }
                if (!waits) foreach (var over in arrivals.Where(a => a.Waits)) ended?.Invoke(over.Row);
            }
            foreach (var row in candidates)
            {
                if (row.Base is { } saved)
                {
                    if (row.Local?.FileId != saved.LocalFileId) Join(Side.Local, saved.LocalFileId, saved.IsFolder, departed: true);
                    if (row.Remote?.Id != saved.RemoteId) Join(Side.Remote, saved.RemoteId, saved.IsFolder, departed: true);
                    continue;
                }
                if (row.Local is { } local) Join(Side.Local, local.FileId, local.IsFolder, departed: false);
                if (row.Remote is { } remote) Join(Side.Remote, remote.Id, remote.IsFolder, departed: false);
            }
            return moves;
        }
        finally
        {
            localArrival?.Dispose();
            localSource?.Dispose();
            remoteArrival?.Dispose();
            remoteSource?.Dispose();
        }
    }
    private static readonly string Forbidden = SavedNotice.Of(nameof(TextKey.FailNameForbidden), string.Empty);

    private static (Dictionary<string, ItemRow> Selected, List<ItemRow> Candidates) ReadCandidates(StoreConnection c, PairDef pair, long nowMs, int limit)
    {
        var rows = c.Rows(SqlKey.Due, StoreConnection.Row, ("p", pair.Id), ("now", nowMs), ("limit", limit));
        var selected = rows.ToDictionary(row => row.Key);
        // Match the seed paths and their enclosing folders in the same snapshot. PlanMoves lets
        // an outer folder move carry its subtree, regardless of which endpoint became due first.
        var ancestors = rows.SelectMany(r => PathNames.Ancestors(r.Key)).Distinct().Where(k => !selected.ContainsKey(k)).ToArray();
        var candidates = new List<ItemRow>(rows);
        if (ancestors.Length != 0)
            candidates.AddRange(c.Rows(SqlKey.DueMoveFolders, StoreConnection.Row, ("p", pair.Id), ("ancestors", System.Text.Json.JsonSerializer.Serialize(ancestors))));
        return (selected, candidates);
    }
}
