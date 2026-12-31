using static System.Globalization.CultureInfo;
using System.Diagnostics;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

public sealed class Repair
{
    private Repair() { }
    private readonly Stopwatch walk = new(), list = new();
    private long localRows, remoteRows, found; // Found leaves out the deleted names.
    private JournalPosition? start; // Null until the change journal told where it stands.
    private LocalFacts? refused; // The range's own folder, when the folder above lists it and it cannot be opened.
    private string cursor = "";

    // Both enumerations must finish in this repair session before either completeness flag can authorize marking missing rows.
    // Without listRemote only the local side is walked and merged; the Dropbox cursor continues.
    /// <summary>Runs one repair by the pair's saved rules and returns the completeness flags and dirty-row count.</summary>
    public static async Task<RepairResult> RunAsync(PairDef pair, ILocalObserver volume, IObservedStore store,
        IRemoteReader reader, bool firstSync, string? rangePath, ILog log, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null, bool requested = false, bool listRemote = true, Func<bool>? retire = null, Func<bool>? stillLinked = null, DateTimeOffset? began = null, bool forFirstSync = false)
    {
        var scan = new Repair();
        var range = PathNames.Composed(rangePath ?? "");
        int dirtied = 0;
        bool local = false, remote = false;
        var merge = new Stopwatch();
        log.Line(LogLine.Of(LogLine.StageKind, nameof(TextKey.StageRepair), range, requested ? LogLine.Requested : LogLine.Automatic, LogLine.InProgressOutcome));
        var slot=PairActivitySlot.Current.Value;
        var started=slot?.Attempt?.RepairStartedAtUtc??began;
        if(slot!=null) slot.Attempt=new(PairActivityKind.Starting,RepairFolder:range.Length==0?pair.LocalRoot:range,RepairLocalRows:0,RepairRemoteRows:listRemote?0:null,
            RepairLocalComplete:false,RepairRemoteComplete:listRemote?false:null,RepairStartedAtUtc:started,RepairFirstSync:forFirstSync);
        try
        {
            await using var session = await store.OpenRepairAsync(pair.Id, firstSync, range.Length == 0 ? null : PathNames.Fold(range), ct);
            using var scans = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ct = scans.Token;
            var localScan = Task.Run(() => scan.Walk(pair, session.Scope, volume, range, session, scans, owned, reconcile, log), ct);
            var remoteScan = listRemote ? scan.List(pair, session.Scope, reader, range, firstSync, session, scans, log) : Task.FromResult(false);
            await Task.WhenAll(localScan, remoteScan);
            local = await localScan;
            remote = await remoteScan;
            // A range can span several listings. Its saved position covers even the first direct read.
            if (remote && reader.ValidateListing is { } validate)
            {
                await validate(range.Length == 0 ? scan.cursor : await store.RemoteCursorAsync(pair.Id, ct), ct);
                if (slot != null) lock (slot) slot.Attempt = slot.Attempt! with { RepairRemoteComplete = true };
            }
            var bound = !local && range.Length == 0 || stillLinked?.Invoke() != false;
            var unread = !local && bound && range.Length != 0 && scan.start != null;
            if (unread) await scan.StoreUnread(pair, session.Scope, volume, store, range, owned, ct);
            local &= bound;
            if (slot != null) scan.BeginCompare(slot,retire,ct);
            merge.Start(); dirtied = range.Length == 0 ? await session.MergeAsync(local, remote, ct)
                : await session.MergeAsync(local && remote, remote, ct, scan.start); merge.Stop(); // One item is stored with both sides or not at all.
            return new(local, remote, dirtied, scan.start ?? new(0, 0), scan.cursor, unread);
        }
        catch { local = remote = false; throw; }
        finally
        {
            var stopped = retire?.Invoke() == true;
            if(slot!=null) slot.Attempt=new(PairActivityKind.Starting,RepairStartedAtUtc:started);
            if (stopped) log.Line(LogLine.Of(LogLine.StageKind, nameof(TextKey.StageRepair), range, LogLine.Stopped, LogLine.EndedOutcome));
            else scan.LogEnd(log,range,dirtied,local,listRemote ? remote : null,merge);
        }
    }

    // The folder is unknown, never empty: it gets the notice of an unreadable item, and nothing it held counts as gone. Nothing else of the
    // broken scan is stored. A journal or a pair root that cannot be read throws here, so its failure is not taken for the folder's.
    private async Task StoreUnread(PairDef pair, PathScope scope, ILocalObserver volume, IObservedStore store, string range, bool owned, CancellationToken ct)
    {
        volume.Head();
        volume.ReadRangeRoot(pair, range.Split('/')[0], owned, scope, null);
        var known = await store.LocalAsync(pair.Id, range, ct);
        await using var mark = await store.OpenRepairAsync(pair.Id, false, PathNames.Fold(range), ct);
        await mark.AddLocalAsync([new(range, refused ?? LocalFacts.Unread(known?.IsFolder ?? true, listedId: known?.FileId ?? 0))], ct);
        await mark.MergeAsync(true, false, ct, start);
    }

    private void BeginCompare(PairActivitySlot slot,Func<bool>? retire,CancellationToken ct)
    {
        lock (slot) {
            // CancelAsync marks the parent synchronously, but the linked scan token can still lag it.
            if (retire?.Invoke() == true) throw new OperationCanceledException(ct);
            slot.SetPhase(PairActivityKind.Compare,localRows+remoteRows);
        }
    }

    private void LogEnd(ILog log,string range,int dirtied,bool local,bool? remote,Stopwatch merge) {
        log.Line(LogLine.Of(LogLine.StageKind, nameof(TextKey.StageRepair), range, LogLine.RepairEnd(dirtied, local, remote,
            (walk.ElapsedMilliseconds, localRows), (list.ElapsedMilliseconds, remoteRows), merge.ElapsedMilliseconds), LogLine.EndedOutcome));
    }

    private async Task<bool> Walk(PairDef pair, PathScope scope, ILocalObserver volume, string? rangePath, IRepairSession session,
        CancellationTokenSource scans, bool owned, Action<string,long,bool>? reconcile, ILog log)
    {
        var ct = scans.Token; var slot=PairActivitySlot.Current.Value; if(slot!=null) lock(slot) slot.LocalReadToken++;
        walk.Start();
        try
        {
            start = volume.Head();
            LocalSeen? root = null;
            if (rangePath is {Length: > 0})
            {
                root = volume.ReadRangeRoot(pair, rangePath, owned, scope, reconcile);
                if (root == null) return scope.Hides(rangePath, null, null);
                if (!PathNames.Same(root.Path, rangePath)) return false;
                if (root.Facts is { IsFolder: true, Size: < 0, SkipReason: null } closed) { refused = closed; return false; } // The walk would find nothing in it.
                if (root.Facts != null) { await session.AddLocalAsync([root], ct); localRows++; if(slot!=null) lock(slot) slot.Attempt=slot.Attempt! with {RepairLocalRows=localRows}; }
            }
            await foreach (var batch in volume.WalkAsync(pair, scope, root, ct, owned, reconcile))
            {
                await session.AddLocalAsync(batch.Seen, ct);
                if (batch.Unread.Count != 0) await session.AddLocalAsync(batch.Unread, ct);
                localRows += batch.Seen.Count + batch.Unread.Count;
                if(slot!=null) lock(slot) slot.Attempt=slot.Attempt! with {RepairLocalRows=localRows};
            }
            slot?.Note(a => a with { RepairLocalComplete = true });
            return true;
        }
        catch (Exception e) when (e is InsufficientSpaceException || LocalErrors.RootStop(e) != null) { scans.Cancel(); throw; }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.Line(LogLine.Of("Wait", nameof(TextKey.ReadLocalFailed), rangePath ?? "", e.Message, nameof(Outcome.Transient)));
            return false;
        }
        finally { walk.Stop(); if(slot!=null) lock(slot) slot.LocalReadToken--; }
    }

    // The ID says whether it is the saved folder. Returns the space the folder is in, which changes when the account moves.
    internal static async Task<string> VerifyRemoteRootAsync(PairDef pair, IRemoteReader reader, CancellationToken ct)
    {
        var (rootId, rootNs) = await reader.RootIdAsync(pair.RemoteRoot, ct);
        if (pair.Roots is {} saved && saved.RemoteRootId != rootId)
            throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged));
        return rootNs;
    }

    // Stage each page before accepting its cursor; an incomplete listing must not mark missing remote rows.
    private async Task<bool> List(PairDef pair, PathScope scope, IRemoteReader reader, string range, bool firstSync,
        IRepairSession session, CancellationTokenSource scans, ILog log)
    {
        var ct = scans.Token; var slot=PairActivitySlot.Current.Value; if(slot!=null) lock(slot) slot.RemoteReadToken++;
        list.Start();
        try
        {
            var listingSuffices = reader.ValidateListing == null;
            reader = reader.For(scope); // The reader and the store leave out the same: what only one of them hid would count as gone.
            await VerifyRemoteRootAsync(pair, reader, ct);
            // Only the pair's whole listing shows a respelled item; the merge keeps to the range.
            var listed = RelativePaths.IsRespelled(range) ? "" : range;
            var path = PathNames.RootedDropboxPath(pair.RemoteRoot, listed);
            if (listed.Length != 0)
            {
                var root = await reader.ReadOneAsync(path, ct);
                remoteRows += await Stage([root], pair, scope, session, firstSync, ct);
                if (root.Facts is not {IsFolder:true, Size:>=0}) return Complete();
            }
            return await ListPages(path, listed, range, pair, scope, reader, firstSync, session, log, slot, ct) && Complete();

            bool Complete()
            {
                if (listingSuffices) slot?.Note(a => a with { RepairRemoteComplete = true });
                return true;
            }
        }
        catch (InsufficientSpaceException) { scans.Cancel(); throw; }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.Line(LogLine.Of("Failed", nameof(TextKey.ReadDropboxFailed), range, "", "", e));
            if (e is RemoteReadStoppedException) throw;
            return false;
        }
        finally { list.Stop(); if(slot!=null) lock(slot) slot.RemoteReadToken--; }
    }

    // One Dropbox listing: the direct steps only choose the folder where the same page reader starts its recursive listing.
    private async Task<bool> ListPages(string path, string listed, string range, PairDef pair, PathScope scope, IRemoteReader reader, bool firstSync,
        IRepairSession session,ILog log,PairActivitySlot? slot,CancellationToken ct)
    {
        // History needs deleted names even below folders that no longer exist. Only a whole listing gives a feed cursor.
        var key = PathNames.Fold(listed);
        var direct = !firstSync && key.Length != 0 && !scope.CoversKey(Side.Remote, key);
        while (direct && scope.HasRuleAtOrUnder(Side.Remote, key))
        {
            string? child = null;
            bool recursive = false;
            void Inspect(RemoteSeen entry, RemoteSeen? row)
            {
                if (entry.Facts == null || !PathNames.Same(PathNames.Parent(entry.Path), path)) throw new InvalidDataException();
                if (recursive) return;
                var name = PathNames.Name(entry.Path);
                // A held name can stand for other paths that only the recursive listing protects.
                recursive = entry.Facts.Size == -1 || RelativePaths.IsRespelled(name) ||
                    entry.Facts.IsFolder && (entry.Facts.Size < 0 || StageNames.IsStage(name));
                if (recursive || !entry.Facts.IsFolder || row == null) return;
                var childKey = PathNames.Fold(row.Path);
                if (scope.CoversKey(Side.Remote, childKey)) return;
                recursive = child != null;
                child = entry.Path;
                key = childKey;
            }
            if (!await Read(reader.ChildrenAsync(path, ct), Inspect)) return false;
            if (child == null && !recursive) return true;
            if (slot != null) lock (slot) slot.ListingOrdinal++;
            if (recursive) break;
            path = child!;
        }
        return await Read(reader.ListAsync(path, firstSync, ct), null);

        async Task<bool> Read(IAsyncEnumerable<RemotePage> pages, Action<RemoteSeen, RemoteSeen?>? inspect)
        {
            bool terminal = false;
            var stamp = Stopwatch.GetTimestamp();
            await foreach (var page in pages)
            {
                remoteRows += await Stage(page.Entries, pair, scope, session, firstSync, ct, inspect);
                log.Line(LogLine.Of(LogLine.StageKind, nameof(TextKey.StageDropboxPages), range, Text.Get(TextKey.DropboxPageStageDetail,
                    (TextArg.Elapsed, Stopwatch.GetElapsedTime(stamp).TotalMilliseconds.ToString("F0", InvariantCulture)),
                    (TextArg.Count, page.Entries.Count.ToString(InvariantCulture))), LogLine.EndedOutcome));
                terminal = !page.HasMore;
                if (!terminal && slot != null) lock (slot) slot.ListingOrdinal++;
                if (terminal && range.Length == 0) cursor = page.Cursor;
                stamp = Stopwatch.GetTimestamp();
            }
            return terminal;
        }
    }

    private async Task<int> Stage(IReadOnlyList<RemoteSeen> entries, PairDef pair, PathScope scope,
        IRepairSession session, bool firstSync, CancellationToken ct, Action<RemoteSeen, RemoteSeen?>? inspect = null)
    {
        var root = PathNames.TrimDropboxRoot(pair.RemoteRoot);
        var rows = new List<RemoteSeen>(entries.Count);
        foreach (var entry in entries)
        {
            using var reading=PairActivitySlot.Current.Value?.At(PairActivityKind.CheckRemote,entry.Path);
            var row = scope.InPair(root, entry);
            inspect?.Invoke(entry, row);
            if (row != null) rows.Add(row);
            if (row?.Facts != null) found++;
        }
        await session.AddRemoteAsync(rows, ct);
        PairActivitySlot.Current.Value?.Note(a => a with { RepairRemoteRows = found });
        if (firstSync) await session.AddDeletedNamesAsync(rows.Where(e => e.Facts == null).Select(e => PathNames.Key(e.Path)).ToArray(), ct);
        return rows.Count;
    }
}
