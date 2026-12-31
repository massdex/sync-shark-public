using System.Globalization;
using SyncShark.Dropbox;

namespace SyncShark.Cases.Tests.Fakes;

/// <summary>The fake account's contents: the current tree, every revision, the deletions and the change log its cursors point into.
/// Published entries, revisions and log rows are immutable snapshots.
/// The user, seeding, listing and cursor calls take the lock themselves; the calls a writer or reader joins need the caller to hold <see cref="Lock"/>.</summary>
internal sealed class AccountTree(TimeProvider clock)
{
    internal object Lock => tree;
    internal TimeSpan ServerOffset { get; set; }
    internal bool ChildrenFirstTombstones { get; set; }
    internal long NextRevision => nextRev + 1;
    internal static WriteResult TooManyFiles => new(Outcome.Permanent, null, nameof(TextKey.FailDropboxTooManyFiles), null);
    private readonly Dictionary<string, RemoteSeen> tree = new(PathNames.Comparer);
    private readonly Dictionary<string, (RemoteFacts Facts, byte[] Bytes)> revisions = [];
    private readonly Dictionary<string, DeletionRecord> absent = new(PathNames.Comparer);
    private readonly List<RemoteSeen> log = [];
    private TaskCompletionSource pulse = NewPulse();
    private long nextId, nextRev;
    private DateTimeOffset Now => clock.GetUtcNow() + ServerOffset;
    private static TaskCompletionSource NewPulse() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static string PathOf(string p) => PathNames.RootedDropboxPath("", PathNames.TrimDropboxRoot(p).TrimStart('/'));
    internal static bool Below(string path, string root) => PathNames.RelativeUnderDropboxRoot(root, path) != null;
    internal static WriteResult Done(RemoteFacts? f) => new(Outcome.Done, f, null, null);
    internal static WriteResult Changed => new(Outcome.Changed, null, nameof(TextKey.FailChanged), null);
    internal static WriteResult Refused(string reason) => new(Outcome.Permanent, null, nameof(TextKey.DropboxRefused) + "\t" + reason, null);
    internal RemoteSeen? Get(string path) => tree.GetValueOrDefault(path);
    // Dropbox accepts an item's identity wherever it accepts its path.
    internal RemoteSeen? At(string address) => address.StartsWith("id:", StringComparison.Ordinal) ? tree.Values.FirstOrDefault(r => r.Facts?.Id == address) : Get(PathOf(address));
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
    internal bool FileAncestor(string path) => PathNames.Ancestors(path).Any(a => Get(a)?.Facts?.IsFolder == false);
    private RemoteFacts Folder(string path) => Put(path, new(true, $"id:{++nextId}", null, null, 0, 0));
    private void Parents(string path)
    {
        foreach (string a in PathNames.Ancestors(path).Reverse()) if (!tree.ContainsKey(a)) Folder(a);
    }
    internal RemoteFacts File(string path, byte[] bytes, long modified)
    {
        Parents(path);
        var old = Get(path);
        string id = old?.Facts?.Id ?? $"id:{++nextId}", rev = $"rev:{++nextRev}";
        using var hash = new ContentHash();
        hash.Append(bytes);
        var facts = new RemoteFacts(false, id, rev, hash.Finish(), bytes.LongLength, modified);
        revisions.Add(rev, (facts, bytes));
        return Put(old?.Path ?? path, facts);
    }
    /// <summary>Retained revisions, including versions whose paths no longer exist.</summary>
    internal IReadOnlyList<RemoteFacts> History { get { lock (tree) return revisions.Values.Select(v => v.Facts).ToArray(); } }
    internal (RemoteFacts Facts, byte[] Bytes)? Revision(string rev) => revisions.TryGetValue(rev, out var found) ? found : null;
    internal DeletionRecord? LastDeletion(string path) => absent.GetValueOrDefault(path);
    internal Stream OpenRevision(string rev)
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
    internal WriteResult Relocate(string from, string to, bool visible, int? fileLimit)
    {
        if (Get(from) is not { } root || (!PathNames.Same(from, to) && tree.ContainsKey(to))) return Changed;
        if (from.Length == 0 || to.Length == 0 || Below(to, from) || FileAncestor(to)) return Refused("path/conflict");
        var rows = Subtree(root.Path);
        if (rows.Count(r => !r.Facts!.IsFolder) > fileLimit) return TooManyFiles;
        Parents(to);
        foreach (var row in ChildrenFirstTombstones ? rows.OrderByDescending(r => r.Path.Length).AsEnumerable() : rows) Remove(row, false, visible);
        foreach (var row in rows) Put(to + row.Path[root.Path.Length..], row.Facts!.IsFolder ? row.Facts : Moved(row.Facts), visible);
        return Done(Get(to)!.Facts);
    }
    // Dropbox gives a file a new revision at every move and rename, also below a moved folder; the old one can still be read.
    private RemoteFacts Moved(RemoteFacts facts)
    {
        string rev = $"rev:{++nextRev}";
        var moved = facts with { Rev = rev };
        revisions.Add(rev, (moved, revisions[facts.Rev!].Bytes));
        return moved;
    }
    internal WriteResult Delete(string path, string? rev)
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
            if (Relocate(from, to, !PathNames.CaseOnly(from, to), null).Outcome != Outcome.Done) throw new IOException(from);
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
    // What a listing covers, and so what following it reports: everything below its folder, or only the folder's direct children.
    private const char EverythingBelow = ':', DirectChildren = '>';
    private static bool Covers(string root, bool recursive, string path) => recursive ? Below(path, root) : PathNames.Same(PathNames.Parent(path), root);
    // The root and what the listing covers travel with the log offset, so cursors can be resumed after the reader restarts.
    internal static string Cursor(string root, int pos, bool recursive) => pos.ToString(CultureInfo.InvariantCulture) + (recursive ? EverythingBelow : DirectChildren) + root;
    internal (string Root, int Pos, bool Recursive) Parse(string cursor)
    {
        int split = cursor.AsSpan().IndexOfAny(EverythingBelow, DirectChildren);
        if (split < 1 || !int.TryParse(cursor.AsSpan(0, split), NumberStyles.None, CultureInfo.InvariantCulture, out int pos) || pos > log.Count)
            throw new ListingCursorResetException(new InvalidDataException(cursor));
        return (cursor[(split + 1)..], pos, cursor[split] == EverythingBelow);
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
    internal string HeadCursor(string remotePath) { lock (tree) return Cursor(PathOf(remotePath), log.Count, true); }
    internal (RemoteSeen[] Entries, string Cursor) Snapshot(string remotePath, bool includeDeleted = false, bool recursive = true)
    {
        string root = PathOf(remotePath);
        lock (tree)
        {
            if (!recursive && root.Length != 0 && Get(root)?.Facts == null) throw new FileNotFoundException(root);
            if (root.Length != 0 && Get(root)?.Facts?.IsFolder != true) throw new InventoryIncompleteException(root, null);
            var rows = tree.Values.AsEnumerable();
            if (includeDeleted) rows = rows.Concat(absent.Keys.Select(p => new RemoteSeen(p, null)));
            var snapshot = rows.Where(r => Covers(root, recursive, r.Path)).OrderBy(r => r.Path, StringComparer.Ordinal).ToArray();
            return (snapshot, Cursor(root, log.Count, recursive));
        }
    }
    internal RemotePage Continue(string cursor, int size)
    {
        lock (tree)
        {
            var (root, pos, recursive) = Parse(cursor);
            List<RemoteSeen> rows = [];
            while (pos < log.Count)
            {
                var entry = log[pos];
                if (Covers(root, recursive, entry.Path)) { if (rows.Count == size) break; rows.Add(entry); }
                pos++;
            }
            return new(rows, Cursor(root, pos, recursive), pos < log.Count);
        }
    }
    /// <summary>Completes once the log has an entry after the cursor.</summary>
    internal Task ChangedAfter(string cursor)
    {
        lock (tree) return Parse(cursor).Pos < log.Count ? Task.CompletedTask : pulse.Task;
    }
}
