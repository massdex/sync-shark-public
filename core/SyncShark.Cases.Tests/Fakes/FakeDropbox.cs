using System.Globalization;
using System.Runtime.CompilerServices;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Fakes;

/// <summary>One in-memory account. All published entries, revisions and log rows are immutable snapshots.</summary>
public sealed class FakeDropbox(TimeProvider clock) : IRemoteReader, IRemoteWriter
{
    private readonly Dictionary<string, RemoteSeen> tree = new(PathNames.Comparer);
    private readonly Dictionary<string, (RemoteFacts Facts, byte[] Bytes)> revisions = [];
    private readonly Dictionary<string, DeletionRecord> absent = new(PathNames.Comparer);
    private readonly List<RemoteSeen> log = [];
    private TaskCompletionSource pulse = NewPulse();
    private long nextId, nextRev;
    private DateTimeOffset accountReady, writesReady;
    private static readonly EngineSettings Settings = SettingsParser.Load();
    public FakeDropboxUser User => new(this);
    public Faults Faults { get; } = new();
    public int UploadBatchMaximum { get; init; } = Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch);
    internal Action? DuringDownload { get; set; }
    internal Action<string>? BeforeMove { get; set; }
    public string Provider => "dropbox";
    public string NamespaceId { get; init; } = "namespace";
    public TimeSpan ServerOffset { get => Clock?.Offset ?? TimeSpan.Zero; init => Clock = (value, TimeSpan.Zero); }
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get; init; }
    internal bool ChildrenFirstTombstones { get; init; }
    internal TimeSpan ContinuationLatency { get; init; }
    // One row per default page makes partial lists observable even in the smallest multi-entry fixture.
    public int PageSize { get; init; } = 1;
    public int MoveFileLimit { get; init; } = Routes.RelocationFiles; // Dropbox move_batch_v2 too_many_files limit.
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Runs after an uncertain write took effect, before its reply or the next member.</summary>
    public Action<Fault>? AfterLostWrite { get; set; }
    public Action<string>? RacingEdit { get; set; }
    private DateTimeOffset Now => clock.GetUtcNow() + ServerOffset;
    private static TaskCompletionSource NewPulse() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static string PathOf(string p) => PathNames.RootedDropboxPath("", PathNames.TrimDropboxRoot(p).TrimStart('/'));
    private static bool Below(string path, string root) => PathNames.RelativeUnderDropboxRoot(root, path) != null;
    private static WriteResult Done(RemoteFacts? f) => new(Outcome.Done, f, null, null);
    private static WriteResult Changed => new(Outcome.Changed, null, nameof(TextKey.FailChanged), null);
    private static WriteResult Lost => new(Outcome.Lost, null, nameof(TextKey.FailDropboxOutcomeUnknown), null);
    private static WriteResult Refused(string reason) => new(Outcome.Permanent, null, nameof(TextKey.DropboxRefused) + "\t" + reason, null);
    private RemoteSeen? Get(string path) => tree.GetValueOrDefault(path);
    private void Publish(RemoteSeen entry)
    {
        log.Add(entry);
        pulse.TrySetResult();
        pulse = NewPulse();
    }
    private RemoteFacts Put(string path, RemoteFacts facts, bool visible = true)
    {
        var entry = new RemoteSeen(path, facts);
        tree[path] = entry;
        absent.Remove(path);
        if (visible) Publish(entry);
        return facts;
    }
    private bool FileAncestor(string path) => PathNames.Ancestors(path).Any(a => Get(a)?.Facts?.IsFolder == false);
    private RemoteFacts Folder(string path) => Put(path, new(true, $"id:{++nextId}", null, null, 0, 0));
    private void Parents(string path)
    {
        foreach (string a in PathNames.Ancestors(path).Reverse()) if (!tree.ContainsKey(a)) Folder(a);
    }
    private RemoteFacts File(string path, byte[] bytes, long modified)
    {
        Parents(path);
        var old = Get(path);
        string id = old?.Facts?.Id ?? $"id:{++nextId}", rev = $"rev:{++nextRev}";
        using var hash = NewHash();
        hash.Append(bytes);
        var facts = new RemoteFacts(false, id, rev, hash.Finish(), bytes.LongLength, modified);
        revisions.Add(rev, (facts, bytes));
        return Put(old?.Path ?? path, facts);
    }
    /// <summary>Retained revisions, including versions whose paths no longer exist.</summary>
    public IReadOnlyList<RemoteFacts> History { get { lock (tree) return revisions.Values.Select(v => v.Facts).ToArray(); } }
    public Stream OpenRevision(string rev)
    {
        lock (tree) return new MemoryStream(revisions[rev].Bytes, false);
    }
    private RemoteSeen[] Subtree(string path) => tree.Values.Where(e => PathNames.Same(e.Path, path) || Below(e.Path, path)).ToArray();
    private void Remove(RemoteSeen row, bool deletion, bool visible = true)
    {
        tree.Remove(row.Path);
        if (!visible) return;
        absent[row.Path] = new(true, deletion ? Now : null, row.Facts!.Hash);
        Publish(new(row.Path, null));
    }
    private WriteResult Relocate(string from, string to, bool visible, bool enforceLimit)
    {
        if (Get(from) is not { } root || (!PathNames.Same(from, to) && tree.ContainsKey(to))) return Changed;
        if (from.Length == 0 || to.Length == 0 || Below(to, from) || FileAncestor(to)) return Refused("path/conflict");
        var rows = Subtree(root.Path);
        if (enforceLimit && rows.Count(r => !r.Facts!.IsFolder) > MoveFileLimit) return new(Outcome.Permanent, null, nameof(TextKey.FailDropboxTooManyFiles), null);
        Parents(to);
        foreach (var row in ChildrenFirstTombstones ? rows.OrderByDescending(r => r.Path.Length).AsEnumerable() : rows) Remove(row, false, visible);
        foreach (var row in rows) Put(to + row.Path[root.Path.Length..], row.Facts!, visible);
        return Done(root.Facts);
    }
    private WriteResult Delete(string path, string? rev)
    {
        if (Get(path)?.Facts is not {} facts || facts.Rev != rev) return Changed;
        foreach (var row in Subtree(path)) Remove(row, true);
        return Done(null);
    }
    internal RemoteFacts UserFolder(string path)
    {
        lock (tree)
        {
            path = PathOf(path);
            if (path.Length == 0 || tree.ContainsKey(path) || FileAncestor(path)) throw new IOException(path);
            Parents(path); return Folder(path);
        }
    }
    internal RemoteFacts UserFile(string path, byte[] bytes, long? modified, bool edit)
    {
        lock (tree)
        {
            path = PathOf(path);
            if (path.Length == 0 || tree.ContainsKey(path) != edit || Get(path)?.Facts?.IsFolder == true || FileAncestor(path)) throw new IOException(path);
            return File(path, bytes.ToArray(), modified ?? Now.ToUnixTimeSeconds());
        }
    }
    internal void ReplaceFolder(string path,byte[] bytes,long? modified)
    {
        lock(tree) { path=PathOf(path); if(Get(path)?.Facts?.IsFolder!=true) throw new IOException(path);
            foreach(var child in Subtree(path)) { absent[child.Path]=new(true,Now,child.Facts!.Hash); Remove(child,true,false); }
            File(path,bytes,modified??Now.ToUnixTimeSeconds()); }
    }
    internal void UserMove(string from, string to)
    {
        lock (tree)
        {
            from = PathOf(from); to = PathOf(to);
            if (Relocate(from, to, !PathNames.CaseOnly(from, to), false).Outcome != Outcome.Done) throw new IOException(from);
        }
    }
    internal void UserDelete(string path)
    {
        lock (tree)
        {
            path = PathOf(path);
            if (Delete(path, Get(path)?.Facts?.Rev).Outcome != Outcome.Done) throw new IOException(path);
        }
    }
    private async Task Ready(bool writing, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan remaining;
            lock (tree) remaining = (writing && writesReady > accountReady ? writesReady : accountReady) - clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero) return;
            await Task.Delay(remaining, clock, ct);
        }
    }
    private WriteResult Limit(FaultKind kind)
    {
        var until = clock.GetUtcNow() + RetryAfter;
        if (kind == FaultKind.NamespaceBusy) writesReady = until; else accountReady = until;
        return new(Outcome.Transient, null, nameof(TextKey.DropboxRefused) + "\t" + (kind == FaultKind.NamespaceBusy ? "too_many_write_operations" : "too_many_requests"), RetryAfter);
    }
    private async Task<bool> ReadFault(string call, int index, int occurrence, CancellationToken ct)
    {
        await Ready(false, ct);
        switch (Faults.Take(call, index, occurrence)?.Kind)
        {
            case null: return false;
            case FaultKind.RateLimited:
                lock (tree) Limit(FaultKind.RateLimited);
                await Ready(false, ct); return false;
            case FaultKind.CursorReset: throw new ListingCursorResetException(new IOException("reset"));
            case FaultKind.ListingFailed when call is nameof(ListAsync) or nameof(ChildrenAsync): return true;
            case FaultKind.LostBeforeWrite when call == nameof(DownloadAsync): throw new IOException("Download interrupted");
            default: throw new InvalidOperationException(call);
        }
    }
    private Task ReadCall(string call, CancellationToken ct) => ReadFault(call, 0, Faults.Begin(call), ct);
    public async Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct)
    {
        await ReadCall(nameof(RootIdAsync), ct);
        lock (tree) return (PathOf(remoteRoot) is { Length: 0 } ? "id:root" : Get(PathOf(remoteRoot))?.Facts is { IsFolder: true } f ? f.Id : throw new DirectoryNotFoundException(remoteRoot), NamespaceId);
    }
    public async Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct)
    {
        await ReadCall(nameof(ReadOneAsync), ct);
        lock (tree) return Get(PathOf(remotePath)) ?? new(PathOf(remotePath), null);
    }
    public async Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct)
    {
        await ReadCall(nameof(LastDeletionAsync), ct);
        lock (tree) return Get(PathOf(remotePath))?.Facts is { IsFolder: false } f ? new(false, null, f.Hash) : absent.GetValueOrDefault(PathOf(remotePath));
    }
    public async Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct)
    {
        await ReadCall(nameof(DownloadAsync), ct);
        lock (tree) return revisions.TryGetValue(rev, out var v) && v.Facts.Id == Get(PathOf(remotePath))?.Facts?.Id ? DuringDownload is { } pause ? new GatedBody(v.Bytes, pause) : new MemoryStream(v.Bytes, false) : throw new FileNotFoundException(remotePath);
    }
    public IContentHash NewHash() => new ContentHash();
    // The root travels with the log offset, so cursors can be resumed after the reader restarts.
    private static string Cursor(string root, int pos) => pos.ToString(CultureInfo.InvariantCulture) + ":" + root;
    private (string Root, int Pos) Parse(string cursor)
    {
        int split = cursor.IndexOf(':');
        if (split < 1 || !int.TryParse(cursor.AsSpan(0, split), NumberStyles.None, CultureInfo.InvariantCulture, out int pos) || pos > log.Count)
            throw new ListingCursorResetException(new InvalidDataException(cursor));
        return (cursor[(split + 1)..], pos);
    }
    // Seed after creating the entry: unreadable metadata is present, not a deletion or a new revision.
    internal void SeedUnreadable(string remotePath)
    {
        lock (tree)
        {
            var row = tree[PathOf(remotePath)];
            Put(row.Path, row.Facts! with { Size = -1 });
        }
    }
    internal void SeedDeletion(string remotePath, DeletionRecord record)
    {
        lock (tree) absent.Add(PathOf(remotePath), record);
    }
    internal string HeadCursor(string remotePath) { lock (tree) return Cursor(PathOf(remotePath), log.Count); }
    internal (RemoteSeen[] Entries, string Cursor) Snapshot(string remotePath, bool includeDeleted = false, bool recursive = true)
    {
        string root = PathOf(remotePath);
        lock (tree)
        {
            if (!recursive && root.Length != 0 && Get(root)?.Facts == null) throw new FileNotFoundException(root);
            if (root.Length != 0 && Get(root)?.Facts?.IsFolder != true) throw new InventoryIncompleteException(root, null);
            var rows = tree.Values.AsEnumerable();
            if (includeDeleted) rows = rows.Concat(absent.Keys.Select(p => new RemoteSeen(p, null)));
            var snapshot = rows.Where(r => recursive ? Below(r.Path, root) : PathNames.Same(PathNames.Parent(r.Path), root)).OrderBy(r => r.Path, StringComparer.Ordinal).ToArray();
            return (snapshot, Cursor(root, log.Count));
        }
    }
    public IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct) => Pages(remotePath, includeDeleted, true, ct);
    public IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct, bool retry = true) => Pages(remotePath, false, false, ct);
    private async IAsyncEnumerable<RemotePage> Pages(string remotePath, bool includeDeleted, bool recursive, [EnumeratorCancellation] CancellationToken ct)
    {
        string call = recursive ? nameof(ListAsync) : nameof(ChildrenAsync);
        int occurrence = Faults.Begin(call);
        bool interrupted = await ReadFault(call, 0, occurrence, ct);
        var (snapshot, cursor) = Snapshot(remotePath, includeDeleted, recursive);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(PageSize);
        for (int at = 0, page = 0; ; page++)
        {
            if (page != 0) interrupted = await ReadFault(call, page, occurrence, ct);
            int count = Math.Min(PageSize, snapshot.Length - at);
            var rows = snapshot[at..(at + count)]; at += count;
            bool more = at < snapshot.Length;
            yield return new(rows, cursor, more || interrupted);
            if (interrupted) throw new InventoryIncompleteException("Listing interrupted", null);
            if (!more) yield break;
        }
    }
    public async Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true)
    {
        await Task.Delay(ContinuationLatency, clock, ct);
        await ReadCall(nameof(ContinueAsync), ct);
        lock (tree)
        {
            var (root, pos) = Parse(cursor);
            List<RemoteSeen> rows = [];
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(PageSize);
            while (pos < log.Count)
            {
                var entry = log[pos];
                if (Below(entry.Path, root)) { if (rows.Count == PageSize) break; rows.Add(entry); }
                pos++;
            }
            return new(rows, Cursor(root, pos), pos < log.Count);
        }
    }
    public async Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct)
    {
        await ReadCall(nameof(WaitForChangeAsync), ct);
        Task wait;
        lock (tree)
        {
            if (Parse(cursor).Pos < log.Count) return true;
            wait = pulse.Task;
        }
        await wait.WaitAsync(ct); return true;
    }
    private void Race(string path)
    {
        if (RacingEdit != null) { RacingEdit(path); return; }
        if (Get(path)?.Facts?.IsFolder == true) UserFile(PathNames.Child(path, "concurrent"), BitConverter.GetBytes(nextRev + 1), null, tree.ContainsKey(PathNames.Child(path, "concurrent")));
        else UserFile(path, BitConverter.GetBytes(nextRev + 1), null, tree.ContainsKey(path));
    }
    private async Task<IReadOnlyList<WriteResult>> Batch<T>(string call, IReadOnlyList<T> items, Func<T, string> target,
        Func<T, FaultKind?, CancellationToken, Task<WriteResult>> apply, CancellationToken ct)
    {
        int occurrence = Faults.Begin(call);
        await Ready(true, ct);
        var results = new WriteResult[items.Count];
        if (Faults.TakeLimit(call, occurrence, items.Count) is {} rejection)
        {
            lock (tree) Array.Fill(results, Limit(rejection.Kind));
            return results;
        }
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = items[i]; var armed = Faults.Take(call, i, occurrence); var fault = armed?.Kind;
            lock (tree)
            {
                if (fault == FaultKind.LostBeforeWrite) { results[i] = Lost; continue; }
                if (fault == FaultKind.Changed) { Race(PathOf(target(item))); results[i] = Changed; continue; }
                if (fault == FaultKind.TooManyFiles && call == nameof(MoveAsync)) { results[i] = new(Outcome.Permanent, null, nameof(TextKey.FailDropboxTooManyFiles), null); continue; }
                if (fault is not (null or FaultKind.LostAfterWrite)) throw new InvalidOperationException(call);
            }
            var result = await apply(item, fault, ct);
            if (result.Outcome == Outcome.Done && fault == FaultKind.LostAfterWrite)
            {
                AfterLostWrite?.Invoke(armed!);
                ct.ThrowIfCancellationRequested();
                result = Lost;
            }
            results[i] = result;
        }
        return results;
    }
    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) =>
        Batch(nameof(CreateFoldersAsync), remotePaths, p => p, (p, _, _) =>
        {
            lock (tree)
            {
                p = PathOf(p);
                return Task.FromResult(Get(p)?.Facts is {} old ? old.IsFolder ? Done(old) : Changed : FileAncestor(p) ? Refused("path/conflict/file_ancestor") : Done(UserFolder(p)));
            }
        }, ct);
    public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) =>
        Batch(nameof(UploadAsync), items, i => i.RemotePath, async (item, _, token) =>
        {
            using var stream = new MemoryStream();
            try { await item.Content.CopyToAsync(stream, token); }
            catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException) { return new(Outcome.Transient, null, nameof(TextKey.ReadLocalFailed), null); }
            token.ThrowIfCancellationRequested();
            lock (tree)
            {
                string path = PathOf(item.RemotePath);
                if (FileAncestor(path)) return Refused("path/conflict/file_ancestor");
                var old = Get(path)?.Facts;
                if (old?.IsFolder == true || old?.Rev != item.IfRev) return Changed;
                long modified = new DateTimeOffset(item.Source.MtimeTicks, TimeSpan.Zero).ToUnixTimeSeconds();
                return Done(File(path, stream.ToArray(), modified));
            }
        }, ct);
    public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) =>
        Batch(nameof(MoveAsync), items, i => i.FromPath, (item, fault, _) =>
        {
            lock (tree)
            {
                string from = PathOf(item.FromPath), to = PathOf(item.ToPath);
                if (PathNames.CaseOnly(from, to))
                {
                    string hop = PathNames.CaseRenamePath(from, Settings.CaseRenameSuffix);
                    var first = Relocate(from, hop, true, true);
                    if (first.Outcome != Outcome.Done || fault == FaultKind.LostAfterWrite) return Task.FromResult(first);
                    from = hop;
                }
                BeforeMove?.Invoke(from);
                return Task.FromResult(Relocate(from, to, true, true));
            }
        }, ct);
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) =>
        Batch(nameof(DeleteAsync), items, i => i.RemotePath, (item, _, _) =>
        {
            lock (tree) return Task.FromResult(Delete(PathOf(item.RemotePath), item.ParentRev));
        }, ct);
}
