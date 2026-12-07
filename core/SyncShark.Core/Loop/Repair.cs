using static System.Globalization.CultureInfo;
using System.Diagnostics;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

public static class Repair
{
    // Both enumerations must finish in this repair session before either completeness flag can authorize marking missing rows.
    public static async Task<RepairResult> RunAsync(PairDef pair, PathScope scope, VolumeFeed volume, IObservedStore store,
        IRemoteReader reader, bool firstSync, string? rangeKey, ILog log, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null, bool requested = false)
    {
        var range = rangeKey ?? "";
        int marked = 0; long localRows = default, remoteRows = default;
        bool local = false, remote = false;
        var walk = new Stopwatch(); var list = new Stopwatch(); var merge = new Stopwatch();
        JournalPosition start = new(0, 0); string cursor = "";
        log.Line(LogLine.Of("Stage", nameof(TextKey.StageRepair), range, requested ? LogLine.Requested : LogLine.Automatic, LogLine.InProgressOutcome));
        try
        {
            await using var session = await store.OpenRepairAsync(pair.Id, firstSync, rangeKey, ct);
            using var scans = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ct = scans.Token;
            async Task Walk()
            {
                walk.Start();
                try
                {
                    start = volume.Head();
                    if (range.Length != 0)
                    {
                        var root = LocalWalk.ReadRangeRoot(pair.LocalRoot, pair.Roots!, range, owned, scope, reconcile);
                        if (root?.Facts != null) { await session.AddLocalAsync([root], ct); localRows++; }
                        if (root?.Facts is not {IsFolder:true, Size:>=0}) { local = true; return; }
                    }
                    await foreach (var batch in LocalWalk.WalkAsync(pair.LocalRoot, pair.Roots!, scope, rangeKey, ct, nominate:owned, reconcile:reconcile))
                    {
                        await session.AddLocalAsync(batch.Seen, ct);
                        foreach (var (key, folder) in batch.Unread) await session.AddUnreadAsync(key, folder, false, ct);
                        foreach (var (key, folder) in batch.Skipped) await session.AddUnreadAsync(key, folder, true, ct);
                        localRows += batch.Seen.Count + batch.Unread.Count + batch.Skipped.Count;
                    }
                    local = true;
                }
                catch (InsufficientSpaceException) { scans.Cancel(); throw; }
                catch (Exception e) when (!ct.IsCancellationRequested && e is not NotImplementedException)
                { local = false; }
                finally { walk.Stop(); }
            }
            // Stage each page before accepting its cursor; a failed or nonterminal listing must not mark missing remote rows.
            async Task List()
            {
                list.Start();
                async Task Stage(IReadOnlyList<RemoteSeen> entries)
                {
                    var rows = new List<RemoteSeen>(entries.Count);
                    foreach (var entry in entries)
                    {
                        if (PathNames.RelativeUnderDropboxRoot(PathNames.TrimDropboxRoot(pair.RemoteRoot), entry.Path) is not {} rel ||
                            StageNames.IsStage(PathNames.Name(rel)) || scope.Excludes(null, rel, entry.Facts?.IsFolder)) continue;
                        rows.Add(entry with {Path = PathNames.NormalizeInventoryPath(rel)});
                    }
                    await session.AddRemoteAsync(rows, ct);
                    if (firstSync) await session.AddDeletedNamesAsync(rows.Where(e => e.Facts == null).Select(e => PathNames.Key(e.Path)).ToArray(), ct);
                    remoteRows += rows.Count;
                }
                try
                {
                    var (rootId, rootNs) = await reader.RootIdAsync(pair.RemoteRoot, ct);
                    if (pair.Roots is {} saved && (saved.RemoteRootId != rootId || saved.RemoteNamespaceId != rootNs))
                        throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged));
                    var path = PathNames.RootedDropboxPath(pair.RemoteRoot, range);
                    if (range.Length != 0)
                    {
                        var root = await reader.ReadOneAsync(path, ct);
                        await Stage([root]);
                        if (root.Facts is not {IsFolder:true, Size:>=0}) { remote = true; return; }
                    }
                    bool terminal = false;
                    var stamp = Stopwatch.GetTimestamp();
                    await foreach (var page in reader.ListAsync(path, firstSync, ct))
                    {
                        await Stage(page.Entries);
                        log.Line(LogLine.Of("Stage", nameof(TextKey.StageDropboxPages), range, Text.Get(TextKey.DropboxPageStageDetail,
                            (TextArg.Elapsed, Stopwatch.GetElapsedTime(stamp).TotalMilliseconds.ToString("F0", InvariantCulture)),
                            (TextArg.Count, page.Entries.Count.ToString(InvariantCulture))), LogLine.EndedOutcome));
                        terminal = !page.HasMore;
                        if (terminal) cursor = page.Cursor;
                        stamp = Stopwatch.GetTimestamp();
                    }
                    remote = terminal;
                }
                catch (InsufficientSpaceException) { scans.Cancel(); throw; }
                catch (Exception e) when (!ct.IsCancellationRequested && e is not NotImplementedException)
                {
                    log.Line(LogLine.Of("Failed", nameof(TextKey.ReadDropboxFailed), range, string.Concat(e.GetType().Name, ": ", e.Message), ""));
                    if (e is RemoteReadStoppedException) throw;
                    remote = false;
                }
                finally { list.Stop(); }
            }
            await Task.WhenAll(Task.Run(Walk, ct), List());
            if (owned && local) local = CloudFiles.Binding(pair.LocalRoot, pair.Id) == true;
            merge.Start(); marked = await session.MergeAsync(local, remote, ct); merge.Stop();
            return new(local, remote, marked, start, cursor);
        }
        catch { local = remote = false; throw; }
        finally
        {
            log.Line(LogLine.Of("Stage", nameof(TextKey.StageRepair), range, Text.Get(TextKey.RepairStageDetail,
                (TextArg.Count, marked.ToString(InvariantCulture)),
                (TextArg.Local, (local ? 1 : 0).ToString(InvariantCulture)),
                (TextArg.Dropbox, (remote ? 1 : 0).ToString(InvariantCulture)),
                (TextArg.Started, walk.ElapsedMilliseconds.ToString(InvariantCulture)),
                (TextArg.SourceCount, localRows.ToString(InvariantCulture)),
                (TextArg.Finished, list.ElapsedMilliseconds.ToString(InvariantCulture)),
                (TextArg.Total, remoteRows.ToString(InvariantCulture)),
                (TextArg.Elapsed, merge.ElapsedMilliseconds.ToString(InvariantCulture))), LogLine.EndedOutcome));
        }
    }
}
