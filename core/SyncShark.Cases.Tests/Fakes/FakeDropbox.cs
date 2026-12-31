using System.Runtime.CompilerServices;
using SyncShark.Dropbox;
using static SyncShark.Cases.Tests.Fakes.AccountTree;

namespace SyncShark.Cases.Tests.Fakes;

/// <summary>The Dropbox client over one in-memory account: reads, batched writes, rate limits and the scripted faults of each call.</summary>
public sealed class FakeDropbox(TimeProvider clock) : IRemoteReader, IRemoteWriter
{
    private readonly AccountTree tree = new(clock);
    private DateTimeOffset accountReady, writesReady;
    private static readonly EngineSettings Settings = SettingsParser.Load();
    /// <summary>The account's user, who edits it from outside.</summary>
    public FakeDropboxUser User => new(this);
    /// <summary>The scripted failures of this client's calls.</summary>
    public Faults Faults { get; } = new();
    /// <inheritdoc/>
    public int UploadBatchMaximum { get; init; } = Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch);
    internal Action? DuringDownload { get; set; }
    internal Action<string>? BeforeMove { get; set; }
    /// <summary>Runs between the two renames of a change of capitals whose fault asks for it; the second one waits for the returned task.</summary>
    internal Func<CancellationToken, Task>? BetweenRenames { get; set; }
    /// <summary>Runs when a wait for a change is about to end, and may answer it first; false tells of no change, and the feed waits again.</summary>
    internal Action<TaskCompletionSource<bool>>? BeforeChangeTold { get; set; }
    private int changesAsked;
    /// <summary>How often the changes after a cursor were asked for.</summary>
    internal int ChangesAsked => Volatile.Read(ref changesAsked);
    /// <inheritdoc/>
    public string Provider => "dropbox";
    /// <inheritdoc/>
    public IRemoteReader ForObserver() => this;
    /// <summary>How far Dropbox's clock is from the test's, taken as exactly known.</summary>
    public TimeSpan ServerOffset { get => Clock?.Offset ?? TimeSpan.Zero; init => Clock = (value, TimeSpan.Zero); }
    /// <inheritdoc/>
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get; set { field = value; tree.ServerOffset = value?.Offset ?? TimeSpan.Zero; } }
    internal bool ChildrenFirstTombstones { init => tree.ChildrenFirstTombstones = value; }
    internal AccountTree Tree => tree;
    // What the checks look at, seed or change directly.
    /// <summary>Retained revisions, including versions whose paths no longer exist.</summary>
    public IReadOnlyList<RemoteFacts> History => tree.History;
    /// <summary>The content of a retained revision.</summary>
    public Stream OpenRevision(string rev) => tree.OpenRevision(rev);
    internal string HeadCursor(string remotePath) => tree.HeadCursor(remotePath);
    internal (RemoteSeen[] Entries, string Cursor) Snapshot(string remotePath, bool includeDeleted = false, bool recursive = true) => tree.Snapshot(remotePath, includeDeleted, recursive);
    internal void ReplaceFolder(string path, byte[] bytes, long? modified) => tree.ReplaceFolder(path, bytes, modified);
    internal void SeedUnreadable(string remotePath) => tree.SeedUnreadable(remotePath);
    internal void SeedDeletion(string remotePath, DeletionRecord record) => tree.SeedDeletion(remotePath, record);
    internal TimeSpan ContinuationLatency { get; init; }
    // One row per default page makes partial lists observable even in the smallest multi-entry fixture.
    internal int PageSize { get; set; } = 1;
    /// <summary>The files one folder move may hold.</summary>
    public int MoveFileLimit { get; init; } = Routes.RelocationFiles; // Dropbox move_batch_v2 too_many_files limit.
    /// <summary>The wait a rate limit asks for.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Runs after an uncertain write took effect, before its reply or the next member.</summary>
    public Action<Fault>? AfterLostWrite { get; set; }
    /// <summary>What another device does to the path when a write meets a change; null writes a new version.</summary>
    public Action<string>? RacingEdit { get; set; }
    private static WriteResult Lost => new(Outcome.Lost, null, nameof(TextKey.FailDropboxOutcomeUnknown), null);
    private async Task Ready(bool writing, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan remaining;
            lock (tree.Lock) remaining = (writing && writesReady > accountReady ? writesReady : accountReady) - clock.GetUtcNow();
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
                lock (tree.Lock) Limit(FaultKind.RateLimited);
                await Ready(false, ct); return false;
            case FaultKind.CursorReset: throw new ListingCursorResetException(new IOException("reset"));
            case FaultKind.ListingFailed when call is nameof(ListAsync) or nameof(ChildrenAsync): return true;
            case FaultKind.LostBeforeWrite when call == nameof(DownloadAsync): throw new IOException("Download interrupted");
            default: throw new InvalidOperationException(call);
        }
    }
    private Task ReadCall(string call, CancellationToken ct) => ReadFault(call, 0, Faults.Begin(call), ct);
    /// <inheritdoc/>
    public async Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct)
    {
        await ReadCall(nameof(RootIdAsync), ct);
        lock (tree.Lock) return (PathOf(remoteRoot) is { Length: 0 } ? "id:root" : tree.Get(PathOf(remoteRoot))?.Facts is { IsFolder: true } f ? f.Id : throw new DirectoryNotFoundException(remoteRoot), "namespace");
    }
    /// <inheritdoc/>
    public async Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct)
    {
        await ReadCall(nameof(ReadOneAsync), ct);
        lock (tree.Lock) return tree.At(remotePath) ?? new(PathOf(remotePath), null);
    }
    /// <inheritdoc/>
    public async Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct)
    {
        await ReadCall(nameof(LastDeletionAsync), ct);
        lock (tree.Lock) return tree.Get(PathOf(remotePath))?.Facts is { IsFolder: false } f ? new(false, null, f.Hash) : tree.LastDeletion(PathOf(remotePath));
    }
    /// <inheritdoc/>
    public async Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct)
    {
        await ReadCall(nameof(DownloadAsync), ct);
        lock (tree.Lock) return tree.Revision(rev) is { } v ? DuringDownload is { } pause ? new GatedBody(v.Bytes, pause) : new MemoryStream(v.Bytes, false) : throw new FileNotFoundException(remotePath);
    }
    /// <inheritdoc/>
    public IContentHash NewHash() => new ContentHash();
    /// <inheritdoc/>
    public IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct) => Pages(remotePath, includeDeleted, true, ct);
    /// <inheritdoc/>
    public IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct, bool retry = true) => Pages(remotePath, false, false, ct);
    private async IAsyncEnumerable<RemotePage> Pages(string remotePath, bool includeDeleted, bool recursive, [EnumeratorCancellation] CancellationToken ct)
    {
        string call = recursive ? nameof(ListAsync) : nameof(ChildrenAsync);
        int occurrence = Faults.Begin(call);
        bool interrupted = await ReadFault(call, 0, occurrence, ct);
        var (snapshot, cursor) = Snapshot(remotePath, includeDeleted, recursive);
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
    /// <inheritdoc/>
    public async Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true)
    {
        Interlocked.Increment(ref changesAsked);
        await Task.Delay(ContinuationLatency, clock, ct);
        await ReadCall(nameof(ContinueAsync), ct);
        lock (tree.Lock)
        {
            var page = tree.Continue(cursor, PageSize);
            // Dropbox, asked after both renames of a change of capitals, tells the name in between only as deleted.
            return page with { Entries = [.. page.Entries.Select(e => e.Path.Contains(Settings.CaseRenameSuffix, StringComparison.Ordinal) && tree.Get(e.Path) == null ? e with { Facts = null } : e)] };
        }
    }
    /// <inheritdoc/>
    public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct)
    {
        var told = new TaskCompletionSource<bool>();
        _ = Tell();
        return told.Task;
        async Task Tell()
        {
            try
            {
                await ReadCall(nameof(WaitForChangeAsync), ct);
                await tree.ChangedAfter(cursor).WaitAsync(ct);
                BeforeChangeTold?.Invoke(told);
                told.TrySetResult(true);
            }
            catch (OperationCanceledException) { told.TrySetCanceled(ct); }
            catch (Exception e) { told.TrySetException(e); }
        }
    }
    private void Race(string path)
    {
        if (RacingEdit != null) { RacingEdit(path); return; }
        if (tree.Get(path)?.Facts?.IsFolder == true) path = PathNames.Child(path, "concurrent");
        tree.UserFile(path, BitConverter.GetBytes(tree.NextRevision), null, tree.Get(path) != null);
    }
    private async Task<IReadOnlyList<WriteResult>> Batch<T>(string call, IReadOnlyList<T> items, Func<T, string> target,
        Func<T, FaultKind?, CancellationToken, Task<WriteResult>> apply, CancellationToken ct)
    {
        int occurrence = Faults.Begin(call);
        await Ready(true, ct);
        var results = new WriteResult[items.Count];
        if (Faults.TakeLimit(call, occurrence, items.Count) is {} rejection)
        {
            lock (tree.Lock) Array.Fill(results, Limit(rejection.Kind));
            return results;
        }
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = items[i]; var armed = Faults.Take(call, i, occurrence); var fault = armed?.Kind;
            lock (tree.Lock)
            {
                if (fault == FaultKind.LostBeforeWrite) { results[i] = Lost; continue; }
                if (fault is FaultKind.Changed or FaultKind.EditedOnTheWay) Race(PathOf(target(item)));
                if (fault == FaultKind.Changed) { results[i] = Changed; continue; }
                if (fault == FaultKind.TooManyFiles && call == nameof(MoveAsync)) { results[i] = TooManyFiles; continue; }
                if (fault is not (null or FaultKind.LostAfterWrite or FaultKind.EditedOnTheWay) && !(fault == FaultKind.ReadBetweenRenames && call == nameof(MoveAsync))) throw new InvalidOperationException(call);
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
    /// <inheritdoc/>
    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) =>
        Batch(nameof(CreateFoldersAsync), remotePaths, p => p, (p, _, _) =>
        {
            lock (tree.Lock)
            {
                p = PathOf(p);
                return Task.FromResult(tree.Get(p)?.Facts is {} old ? old.IsFolder ? Done(old) : Changed : tree.FileAncestor(p) ? Refused("path/conflict/file_ancestor") : Done(tree.UserFolder(p)));
            }
        }, ct);
    /// <inheritdoc/>
    public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) =>
        Batch(nameof(UploadAsync), items, i => i.RemotePath, async (item, _, token) =>
        {
            using var stream = new MemoryStream();
            try { await item.Content.CopyToAsync(stream, token); }
            catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException) { return new(Outcome.Transient, null, nameof(TextKey.ReadLocalFailed), null); }
            token.ThrowIfCancellationRequested();
            lock (tree.Lock)
            {
                string path = PathOf(item.RemotePath);
                if (tree.FileAncestor(path)) return Refused("path/conflict/file_ancestor");
                var old = tree.Get(path)?.Facts;
                if (old?.IsFolder == true || old?.Rev != item.IfRev) return Changed;
                var modified = new DateTimeOffset(item.Source.MtimeTicks, TimeSpan.Zero);
                if (!TimeRules.Unreliable(modified, clock.GetUtcNow())) modified += ServerOffset;
                return Done(tree.File(path, stream.ToArray(), modified.ToUnixTimeSeconds()));
            }
        }, ct);
    /// <inheritdoc/>
    public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) =>
        Batch(nameof(MoveAsync), items, i => i.FromPath, async (item, fault, token) =>
        {
            string from = PathOf(item.FromPath), to = PathOf(item.ToPath);
            lock (tree.Lock)
            {
                if (PathNames.CaseOnly(from, to))
                {
                    string hop = PathNames.CaseRenamePath(from, Settings.CaseRenameSuffix);
                    var first = tree.Relocate(from, hop, true, MoveFileLimit);
                    if (first.Outcome != Outcome.Done || fault == FaultKind.LostAfterWrite) return first;
                    from = hop;
                }
                if (fault != FaultKind.ReadBetweenRenames) return Last();
            }
            await BetweenRenames!(token);
            lock (tree.Lock) return Last();
            WriteResult Last()
            {
                BeforeMove?.Invoke(from);
                return tree.Relocate(from, to, true, MoveFileLimit);
            }
        }, ct);
    // The Dropbox writer's answer when the question after its last wait stops the delete; null sends it.
    internal static async Task<WriteResult?> Stopped(DeleteItem item, CancellationToken ct) => item.Confirm == null || await item.Confirm(ct) ? null : Changed;
    /// <inheritdoc/>
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) =>
        Batch(nameof(DeleteAsync), items, i => i.RemotePath, async (item, _, token) =>
        {
            if (await Stopped(item, token) is { } stopped) return stopped;
            lock (tree.Lock) return tree.At(item.Id ?? item.RemotePath) is { } found ? tree.Delete(found.Path, item.ParentRev) : Changed;
        }, ct);
}
