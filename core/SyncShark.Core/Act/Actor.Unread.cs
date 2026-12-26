namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    /// <summary>Looks at unread files on the PC again and stores what can be read now, as the observer does. Returns the keys of these files;
    /// the next turn decides them. One that still cannot be read keeps its stored state, and so does a synced one that is gone, so this look never reads
    /// as a deletion. One that was never synced and is gone is stored as gone. Another file at its place is left to the observer, which knows where it came from.
    /// What the observer stored during the look stays as well.</summary>
    internal async Task<IReadOnlySet<string>> ReadAgainAsync(IReadOnlyList<ItemRow> unread, CancellationToken ct)
    {
        LocalSeen Look(ItemRow row)
        {
            ct.ThrowIfCancellationRequested();
            var path = On(row, Side.Local);
            LocalFacts? Read()
            {
                try { return files.Read(pair, path); }
                // The folder it was in is missing too. The files check the pair's own folder first, and that one missing or replaced is no IOException.
                catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return null; }
            }
            // A file counts as gone only when the pair's own folder is still there afterwards, which reading it once more checks.
            try { return new(path, Read() ?? (row.Base == null ? Read() : row.Local)); }
            catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException or ItemFailedException) { return new(path, row.Local); }
        }
        var found = unread.Where(row => row.Local is { IsFolder: false, Size: < 0 }).Select(row => (Read: row, Seen: Look(row)))
            .Where(look => look.Seen.Facts is null ||
                look.Seen.Facts is { IsFolder: false, Size: >= 0 } now && (look.Read.Local!.FileId == 0 || look.Read.Local.FileId == now.FileId)).ToArray();
        return found.Length == 0 ? new HashSet<string>() : await observed.ApplyLocalAsync(pair.Id, found, ct);
    }
}
