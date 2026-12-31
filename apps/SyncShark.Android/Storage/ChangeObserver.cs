using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Systems;
using SyncShark.Core.Store;
using Report = (ulong First, bool Arrival, bool Left, bool? IsFolder);

namespace SyncShark.Android.Storage;

/// <summary>Observes primary-storage pairs independently using the kernel facility behind Android FileObserver.</summary>
public sealed class ChangeObserver(IObservedStore store, EngineSettings settings, LocalWrites writes, ILog? appLog = null) : ILocalObserver
{
    private readonly Dictionary<string, PairObservation> pairs = [];
    private readonly ulong generation = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray());
    private ulong position;
    private readonly CancellationTokenSource lifetime = new();
    private bool closed;

    public bool WalksEveryStart => true;

    public JournalPosition Head()
    {
        lock (pairs)
        {
            // Draining can synchronously restart a pair through its repair callback.
            foreach (var member in pairs.Values.ToArray()) ReadAndWake(member);
            return new(generation, position);
        }
    }

    private void ReadAndWake(PairObservation m) { if (Drain(m) && m.Pending.Count != 0 && m.CanRecord) m.Queue.Wake(); }

    public bool CaughtUp(string pairId, JournalPosition head)
    {
        lock (pairs) return pairs.TryGetValue(pairId, out var m) && !m.Lost && m.Scope != null &&
            head.JournalId == generation && m.CanRecord && !(m.Recording <= head.NextUsn) && !m.Pending.Values.Any(p => p.First <= head.NextUsn);
    }

    public async Task ReachedAsync(string pairId, JournalPosition head)
    {
        while (true)
        {
            Task signal;
            lock (pairs)
            {
                if (!pairs.TryGetValue(pairId, out var m) || m.Lost || CaughtUp(pairId, head)) return;
                signal = m.Progress.Task;
            }
            await signal.ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public LocalSeen? ReadRangeRoot(PairDef pair, string path, bool owned, PathScope scope, Action<string, long, bool>? reconcile)
    {
        var m = MemberFor(pair);
        // No round begins from here on until the scan is stored; WalkAsync waits for the one that is being stored now.
        lock (pairs) m.Walking = true;
        // A failure ends this walk, not the observation: every watch stands, and the shared loop tells a refused folder from a failed pair folder.
        return LocalInventory.RangeRoot(pair, path, scope);
    }

    /// <inheritdoc/>
    // One function: one recorder keeps what the listing met for the search of old names after it, and one end tells whether both were completed.
    public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, LocalSeen? rangeRoot, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        bool owned = false, Action<string, long, bool>? reconcile = null)
    {
        var m = await MemberFor(pair).TakeWriterAsync(ct).ConfigureAwait(false);
        try
        {
            lock (pairs) m.Walking = true;
            // The scan of a folder began with these rules. When a round has moved an exclusion since, the scan would take what has the old name now for gone.
            if (m.Scope != null && !(await store.ApplyLocalAsync(pair.Id, [], null, scope, ct).ConfigureAwait(false)).Exclusions.SequenceEqual(scope.Exclusions))
                lock (pairs) Lose(m);
        }
        finally { m.Writer.Release(); }
        var complete = false;
        var start = rangeRoot?.Path ?? string.Empty;
        // A folder that is unread, or has an unread one in it, stays unread here: the round that AttachAsync stores lists it, as after a change of it, and lets
        // it be read only once the old names of what is in it are stored. The scan of a first sync lists it here, as its result needs both sides at once.
        // A folder whose recorded spelling is respelled is not handed on: the round looks that spelling up on the phone, where it is not the name, and would
        // take the folder for gone. Such a folder keeps the scan it had before.
        if (rangeRoot is { Facts: { IsFolder: true, Size: >= 0 } } && !RelativePaths.IsRespelled(start) &&
            scope.Range(PathNames.Key(start)) is not { Scanned: false } &&
            (await store.UnreadFoldersAsync(pair.Id, ct).ConfigureAwait(false)).Any(folder => PathNames.IsSelfOrUnderKey(PathNames.Key(folder), PathNames.Key(start))))
        {
            lock (pairs) Merge(m.Pending, start, (0, true, false, true));
            yield return new([rangeRoot with { Facts = LocalFacts.Unread(true) }], []);
            yield break;
        }
        var recorder = new ObservationRecorder(store, settings.StoreBatchRows, pair, scope, writes, ct);
        try
        {
            // A folder that is gone, or cannot be read, has nothing to list; what was moved out of it is still looked for below.
            if (rangeRoot is null or { Facts: { IsFolder: true, Size: >= 0 } })
                await foreach (var batch in LocalInventory.Walk(pair, scope, rangeRoot, (parent, name, facts, token) => writes.CaseRename.Named(store, pair, parent, name, facts, token),
                    folder => WatchWalked(m, folder), settings.StoreBatchRows, ct, unlisted: (folder, reason) => LogUnlisted(m, folder, reason)))
                {
                    var seen = await recorder.Identified(batch.Seen).ConfigureAwait(false);
                    // Another folder at the place of a left-out one is unread until the round that AttachAsync stores: the rules after the scan tell whether it is listed.
                    foreach (var at in Enumerable.Range(0, seen.Count).Where(i => seen[i].Facts is { IsFolder: true, Size: >= 0 } && scope.IsRuleRoot(PathNames.Key(seen[i].Path))))
                        if (await store.LocalAsync(pair.Id, RelativePaths.StoredPath(seen[at].Path), ct).ConfigureAwait(false) is { } known && known.FileId != seen[at].Facts!.FileId)
                        {
                            seen[at] = seen[at] with { Facts = LocalFacts.Unread(true, listedId: seen[at].Facts!.FileId) };
                            lock (pairs) Merge(m.Pending, seen[at].Path, (0, true, false, true));
                        }
                    yield return batch with { Seen = seen };
                }
            await foreach (var name in recorder.UnprovenNames([PathNames.Key(start)]).ConfigureAwait(false))
                yield return new([name], []);
            complete = true;
        }
        finally
        {
            // A folder below the pair folder that was not walked whole stays unread, so only the walk of the pair can leave a folder unobserved.
            if (!complete && start.Length == 0) lock (pairs) Lose(m);
        }
    }

    private PairObservation MemberFor(PairDef pair)
    {
        lock (pairs)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (pairs.TryGetValue(pair.Id, out var existing)) return existing;
            var m = new PairObservation(pair, settings.JournalPageBufferBytes);
            if (pairs.Count == 0) writes.BeforeDirectoryMove += WatchDestination;
            if (pairs.Count == 0) writes.FolderCaseRename += FollowCaseRename;
            pairs.Add(pair.Id, m);
            return m;
        }
    }

    // The writer has checked/created the parent. Install its watch before rename can emit MOVED_TO.
    private void WatchDestination(PairDef pair, string parent)
    {
        lock (pairs)
        {
            if (!pairs.TryGetValue(pair.Id, out var m)) return;
            try { Watch(m, parent); }
            catch (Exception e) when (e is IOException or ItemFailedException) { } // Watch told a loss or a refusal; observation must not abort the move.
        }
    }

    // Each queue with the folder knows the app's own rename until its reports are read. Each forgets it also when reading fails, but never a later rename's.
    private void FollowCaseRename(string hop, string final, bool running)
    {
        lock (pairs)
        {
            var members = pairs.Values.Where(m => PathNames.RelativeUnderLocalRoot(m.Pair.LocalRoot, hop) != null).ToArray();
            if (running) foreach (var m in members) m.Queue.OwnRename = (hop, final);
            else try { foreach (var m in members) ReadAndWake(m); }
            finally { foreach (var m in members) if (m.Queue.OwnRename == (hop, final)) m.Queue.OwnRename = null; }
        }
    }

    // AttachAsync refuses a walk that lost its observation, so nothing after the loss is worth reading.
    private bool WatchWalked(PairObservation m, string folder)
    {
        bool watched;
        try { watched = Watch(m, folder); }
        catch (IOException e) when (LocalErrors.NativeError(e) == OsConstants.Enospc)
        {
            throw LocalErrors.RootFailure(m.Pair.LocalRoot, TextKey.RootLocalNoWatchLeft, e);
        }
        if (!m.Lost) return watched;
        LocalInventory.CheckRoot(m.Pair);
        throw new IOException(nameof(ObservationLost));
    }

    // False when the system refuses this one folder: it is unread like one that cannot be listed, and the pair stays observed. At the limit of watches it fails
    // with that cause, for the folder's notice.
    private bool Watch(PairObservation m, string folder)
    {
        lock (pairs)
        {
            // Relabel before registering a reused name. A move can still race the native add.
            if (!Drain(m)) return true;
            try
            {
                if (!m.Queue.Watch(folder, out var wd, out var refused) && Drain(m) && !m.Queue.Maps(wd, folder)) Lose(m);
                if (refused == null) return true;
                appLog.Result(nameof(Watch), nameof(RecordKind.Failed), folder, m.Pair.Id, refused);
                return refused.NativeErrorCode == OsConstants.Enospc ? throw new ItemFailedException(folder, TextKey.RootLocalNoWatchLeft, refused) : false;
            }
            catch (IOException e) { Lose(m, failure: e); throw; }
        }
    }

    private void LogUnlisted(PairObservation m, string folder, Exception reason) =>
        appLog.Result(nameof(LocalInventory.Walk), nameof(RecordKind.Failed), folder, m.Pair.Id, reason);

    internal event Action<string, string, bool>? ObservationLost;

    private void Lose(PairObservation m, [System.Runtime.CompilerServices.CallerMemberName] string reason = "", Exception? failure = null)
    {
        if (m.Lost) return;
        if (reason == nameof(InotifyQueue.SelfChanges))
        {
            try { LocalInventory.CheckRoot(m.Pair); }
            catch (Exception e) when (e is ChangedUnderneathException || LocalErrors.IsManagedIoFailure(e)) { failure = e; }
        }
        m.Lost = true;
        var cause = LocalErrors.RootStop(failure)?.ToString() ?? failure?.GetType().Name ?? reason;
        appLog?.Line(LogLine.Of(LogLine.StageKind, nameof(ObservationLost), "", m.Pair.Id + " watcher", cause));
        ObservationLost?.Invoke(m.Pair.Id, failure?.Message ?? reason, m.Queue.AwaitingDestination);
        m.Pulse();
        m.Repair?.Invoke(cause, failure == null ? null : LocalErrors.NativeError(failure));
    }

    private bool Drain(PairObservation m)
    {
        while (!m.Lost)
        {
            if (!m.Queue.Read(out var bytes)) { Lose(m, nameof(InotifyQueue.Read)); return false; }
            if (bytes.IsEmpty) return true;
            while (!bytes.IsEmpty)
            {
                if (m.Queue.Decode(ref bytes, out var folder, out var leaf, out var isFolder, out var arrival, out var left) is { } reason) { Lose(m, reason); return false; }
                if (leaf == null || StageNames.IsStage(leaf)) continue;
                var path = PathNames.Child(folder, leaf);
                ++position;
                Merge(m.Pending, path, (position, arrival, left, isFolder));
                if (m.Pending.Count >= settings.StoreBatchRows) { Lose(m, nameof(PairObservation.Pending)); return false; }
            }
        }
        return false;
    }

    private static void Merge(Dictionary<string, Report> reports, string name, Report later) =>
        reports[name] = reports.TryGetValue(name, out var older) ? Joined(older, later) : later;

    // The last report that knows it tells the kind of what has the name now.
    private static Report Joined(Report older, Report later) =>
        (Math.Min(older.First, later.First), older.Arrival || later.Arrival, older.Left || later.Left, later.IsFolder ?? older.IsFolder);

    /// <inheritdoc/>
    public async Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start,
        Action changed, Action<string, int?> repair, CancellationToken ct, Func<bool>? stillLinked = null, Action<string, long, bool>? reconcile = null)
    {
        var m = await MemberFor(pair).TakeWriterAsync(ct).ConfigureAwait(false);
        try
        {
            lock (pairs)
            {
                m.Scope = scope; m.Repair = repair; m.Changed = changed;
                if (m.Lost || start.JournalId != generation || !m.Walking || start.NextUsn > position) { repair(nameof(AttachAsync), null); return () => false; }
                if (!Drain(m)) return () => false;
                m.Walking = false;
            }
            try { await Record(m, ct, start).ConfigureAwait(false); }
            catch (Exception e) { lock (pairs) Lose(m, failure: e); throw; }
            lock (pairs) m.Pump ??= new ObservationPump(m, pairs, token => Record(m, token), e => { lock (pairs) Lose(m, failure: e); }).Start();
            return () => false;
        }
        finally { m.Writer.Release(); }
    }

    // One method: ReadOn, Reported, Left and GiveBack share the reports this round has taken, and their earliest position is kept until ApplyAsync
    // returns, so the moves left for a later round and the pulse at the end belong to one round.
    private async Task Record(PairObservation m, CancellationToken ct, JournalPosition? start = null)
    {
        JournalPosition end;
        var taken = new Dictionary<string, Report>(StringComparer.Ordinal);
        var last = taken;
        var looks = 0;
        lock (pairs)
        {
            if (!ReadOn() && (start == null || !m.CanRecord || m.Lost)) return;
            end = new(generation, position);
        }
        // After the first read only while the last one brought the first half of a move or one waits: a look at the old name ends after the whole move is queued.
        // While a watched folder's second half is missing, a read that brings nothing is no proof that it left, so none is made. A scan or a full round only takes no
        // new reports: a read that brings none still ends the one before it. What may not be read waits for a later round.
        bool ReadOn()
        {
            lock (pairs)
            {
                if (Left(all: false).Length == 0 && (looks != 0 || m.Pending.Count == 0) || m.Lost) return false;
                if (m.Queue.AwaitingDestination || m.Pending.Count != 0 && (m.Walking || looks >= settings.StoreBatchRows)) return false;
                last = new(m.Pending);
                foreach (var (name, report) in last) Merge(taken, name, report);
                m.Recording = last.Values.Select(p => (ulong?)p.First).Append(m.Recording).Min();
                m.Pending.Clear();
                looks += last.Count;
                return true;
            }
        }
        IEnumerable<(string Path, bool Arrival, bool IsFolder)> Reported()
        {
            do
                foreach (var (name, report) in last) yield return (name, report.Arrival, taken[name].IsFolder == true);
            while (ReadOn());
        }
        // The names that something was moved from without a read after it, or all those of this round.
        string[] Left(bool all) { lock (pairs) { Drain(m); return [.. (all ? taken : last).Concat(m.Pending).Where(p => p.Value.Left).Select(p => p.Key)]; } }
        // These names, or all of the round, are decided by a later round: each waits from its own first report on.
        void GiveBack(IEnumerable<string>? names)
        {
            lock (pairs)
                foreach (var name in names ?? taken.Keys)
                    m.Pending[name] = m.Pending.TryGetValue(name, out var later) ? Joined(taken[name], later) : taken[name];
        }
        LocalInventory.CheckRoot(m.Pair);
        await ObservationRecorder.ApplyAsync(store, settings.StoreBatchRows, m.Pair, m.Scope!(), Reported(), end, writes, folder => Watch(m, folder), ct,
            (folder, reason) => LogUnlisted(m, folder, reason), (Left, GiveBack)).ConfigureAwait(false);
        lock (pairs)
        {
            m.Recording = null;
            m.Pulse();
        }
        m.Changed!();
    }

    public void Detach(string pairId)
    {
        lock (pairs)
        {
            if (!pairs.Remove(pairId, out var m)) return;
            if (pairs.Count == 0) writes.BeforeDirectoryMove -= WatchDestination;
            if (pairs.Count == 0) writes.FolderCaseRename -= FollowCaseRename;
            m.Lost = true;
            m.Stop.Cancel();
            m.Pulse();
            _ = m.CloseAsync();
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        try { await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await DisposeAsync();
    }

    public ValueTask DisposeAsync()
    {
        lock (pairs)
        {
            if (closed) return ValueTask.CompletedTask;
            closed = true;
            lifetime.Cancel();
            foreach (var id in pairs.Keys.ToArray()) Detach(id);
        }
        return ValueTask.CompletedTask;
    }
}
