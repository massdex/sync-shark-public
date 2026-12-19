using static System.Globalization.CultureInfo;
using System.Diagnostics;
using SyncShark.Core.Store;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif

namespace SyncShark.Core.Loop;

public sealed class Repair
{
    private Repair() { }
    private readonly Stopwatch walk = new(), list = new();
    private long localRows, remoteRows;
    private JournalPosition start = new(0, 0);
    private string cursor = "";

    // Both enumerations must finish in this repair session before either completeness flag can authorize marking missing rows.
    // Without listRemote only the local side is walked and merged; the Dropbox cursor continues.
    /// <summary>Runs one repair over the selected scope and returns the completeness flags and dirty-row count.</summary>
    public static async Task<RepairResult> RunAsync(PairDef pair, PathScope scope, ILocalObserver volume, IObservedStore store,
        IRemoteReader reader, bool firstSync, string? rangePath, ILog log, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null, bool requested = false, bool listRemote = true, ObservationTrace? trace = null, Func<bool>? retire = null)
    {
        var scan = new Repair();
        var range = PathNames.Composed(rangePath ?? "");
        int dirtied = 0;
        bool local = false, remote = false;
        var merge = new Stopwatch();
        log.Line(LogLine.Of("Stage", nameof(TextKey.StageRepair), range, requested ? LogLine.Requested : LogLine.Automatic, LogLine.InProgressOutcome));
        var slot=PairActivitySlot.Current.Value;
        if(slot!=null) lock(slot) { slot.RepairFolder=range.Length==0?pair.LocalRoot:range; slot.RepairItems=0; }
        try
        {
            await using var session = await store.OpenRepairAsync(pair.Id, firstSync, range.Length == 0 ? null : PathNames.Fold(range), ct);
            session.Trace = trace;
            using var scans = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ct = scans.Token;
            var localScan = Task.Run(() => scan.Walk(pair, scope, volume, range, session, scans, owned, reconcile, log), ct);
            var remoteScan = listRemote ? scan.List(pair, scope, reader, range, firstSync, session, scans, log) : Task.FromResult(false);
            await Task.WhenAll(localScan, remoteScan);
            local = await localScan;
            remote = await remoteScan;
#if WINDOWS
            if (owned && local) local = CloudFiles.Binding(pair.LocalRoot, pair.Id) == true;
#endif
            if (slot != null) scan.BeginCompare(slot,retire,ct);
            merge.Start(); dirtied = await session.MergeAsync(local, remote, ct); merge.Stop();
            return new(local, remote, dirtied, scan.start, scan.cursor);
        }
        catch { local = remote = false; throw; }
        finally
        {
            var stopped = retire?.Invoke() == true;
            if(slot!=null) lock(slot) slot.RepairFolder=null;
            if (stopped) log.Line(LogLine.Of("Stage", nameof(TextKey.StageRepair), range, LogLine.Stopped, LogLine.EndedOutcome));
            else scan.LogEnd(log,range,dirtied,local,listRemote ? remote : null,merge);
        }
    }

    private void BeginCompare(PairActivitySlot slot,Func<bool>? retire,CancellationToken ct)
    {
        lock (slot) {
            // CancelAsync marks the parent synchronously, but the linked scan token can still lag it.
            if (retire?.Invoke() == true) throw new OperationCanceledException(ct);
            slot.Phase = new(PairActivityKind.Compare,ItemCount:localRows+remoteRows);
        }
    }

    private void LogEnd(ILog log,string range,int dirtied,bool local,bool? remote,Stopwatch merge) {
        log.Line(LogLine.Of("Stage", nameof(TextKey.StageRepair), range, Text.Get(TextKey.RepairStageDetail,
                (TextArg.Count, dirtied.ToString(InvariantCulture)),
                (TextArg.Local, (local ? 1 : 0).ToString(InvariantCulture)),
                (TextArg.Dropbox, remote switch { true => "1", false => "0", null => "skipped" }),
                (TextArg.Started, walk.ElapsedMilliseconds.ToString(InvariantCulture)),
                (TextArg.SourceCount, localRows.ToString(InvariantCulture)),
                (TextArg.Finished, list.ElapsedMilliseconds.ToString(InvariantCulture)),
                (TextArg.Total, remoteRows.ToString(InvariantCulture)),
                (TextArg.Elapsed, merge.ElapsedMilliseconds.ToString(InvariantCulture))), LogLine.EndedOutcome));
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
                if (root.Facts != null) { await session.AddLocalAsync([root], ct); localRows++; if(slot!=null) lock(slot) slot.RepairItems=localRows; }
                if (root.Facts is not {IsFolder:true, Size:>=0}) return true;
            }
            await foreach (var batch in volume.WalkAsync(pair, scope, root, ct, owned, reconcile))
            {
                await session.AddLocalAsync(batch.Seen, ct);
                foreach (var (key, folder) in batch.Unread) await session.AddUnreadAsync(key, folder, ct);
                localRows += batch.Seen.Count + batch.Unread.Count;
                if(slot!=null) lock(slot) slot.RepairItems=localRows;
            }
            return true;
        }
        catch (Exception e) when (e is InsufficientSpaceException || LocalErrors.RootStop(e) != null) { scans.Cancel(); throw; }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not NotImplementedException)
        {
            log.Line(LogLine.Of("Wait", nameof(TextKey.ReadLocalFailed), rangePath ?? "", e.Message, nameof(Outcome.Transient)));
            return false;
        }
        finally { walk.Stop(); if(slot!=null) lock(slot) slot.LocalReadToken--; }
    }

    internal static async Task VerifyRemoteRootAsync(PairDef pair, IRemoteReader reader, CancellationToken ct)
    {
        var (rootId, rootNs) = await reader.RootIdAsync(pair.RemoteRoot, ct);
        if (pair.Roots is {} saved && (saved.RemoteRootId != rootId || saved.RemoteNamespaceId != rootNs))
            throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged));
    }

    // Stage each page before accepting its cursor; an incomplete listing must not mark missing remote rows.
    private async Task<bool> List(PairDef pair, PathScope scope, IRemoteReader reader, string range, bool firstSync,
        IRepairSession session, CancellationTokenSource scans, ILog log)
    {
        var ct = scans.Token; var slot=PairActivitySlot.Current.Value; if(slot!=null) lock(slot) slot.RemoteReadToken++;
        list.Start();
        try
        {
            await VerifyRemoteRootAsync(pair, reader, ct);
            var path = PathNames.RootedDropboxPath(pair.RemoteRoot, range);
            if (range.Length != 0)
            {
                var root = await reader.ReadOneAsync(path, ct);
                remoteRows += await Stage([root], pair, scope, session, firstSync, ct);
                if (root.Facts is not {IsFolder:true, Size:>=0}) return true;
            }
            return await ListPages(path,range,pair,scope,reader,firstSync,session,log,slot,ct);
        }
        catch (InsufficientSpaceException) { scans.Cancel(); throw; }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not NotImplementedException)
        {
            log.Line(LogLine.Of("Failed", nameof(TextKey.ReadDropboxFailed), range, "", "", e));
            if (e is RemoteReadStoppedException) throw;
            return false;
        }
        finally { list.Stop(); if(slot!=null) lock(slot) slot.RemoteReadToken--; }
    }

    private async Task<bool> ListPages(string path,string range,PairDef pair,PathScope scope,IRemoteReader reader,bool firstSync,
        IRepairSession session,ILog log,PairActivitySlot? slot,CancellationToken ct)
    {
        bool terminal = false;
        var stamp = Stopwatch.GetTimestamp();
        await foreach (var page in reader.ListAsync(path, firstSync, ct))
        {
            remoteRows += await Stage(page.Entries, pair, scope, session, firstSync, ct);
            log.Line(LogLine.Of("Stage", nameof(TextKey.StageDropboxPages), range, Text.Get(TextKey.DropboxPageStageDetail,
                (TextArg.Elapsed, Stopwatch.GetElapsedTime(stamp).TotalMilliseconds.ToString("F0", InvariantCulture)),
                (TextArg.Count, page.Entries.Count.ToString(InvariantCulture))), LogLine.EndedOutcome));
            terminal = !page.HasMore;
            if (terminal) cursor = page.Cursor;
            else if(slot!=null) lock(slot) slot.ListingOrdinal++;
            stamp = Stopwatch.GetTimestamp();
        }
        return terminal;
    }

    private static async Task<int> Stage(IReadOnlyList<RemoteSeen> entries, PairDef pair, PathScope scope,
        IRepairSession session, bool firstSync, CancellationToken ct)
    {
        var rows = new List<RemoteSeen>(entries.Count);
        foreach (var entry in entries)
        {
            using var reading=PairActivitySlot.Current.Value?.At(PairActivityKind.CheckRemote,entry.Path);
            if (PathNames.RelativeUnderDropboxRoot(PathNames.TrimDropboxRoot(pair.RemoteRoot), entry.Path) is not {} rel ||
                StageNames.IsStage(PathNames.Name(rel)) || scope.Hides(null, rel, entry.Facts?.IsFolder)) continue;
            rows.Add(entry with {Path = PathNames.NormalizeInventoryPath(rel)});
        }
        await session.AddRemoteAsync(rows, ct);
        if (firstSync) await session.AddDeletedNamesAsync(rows.Where(e => e.Facts == null).Select(e => PathNames.Key(e.Path)).ToArray(), ct);
        return rows.Count;
    }
}
