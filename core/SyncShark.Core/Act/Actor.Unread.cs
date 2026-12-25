namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    /// <summary>Looks at unread files on the PC again and stores what can be read now, as the observer does. Returns the keys of these files;
    /// the next turn decides them. One that still cannot be read keeps its stored state, and so does a synced one that is gone, so this look never reads
    /// as a deletion. One that was never synced and is gone is stored as gone. Another file at its place is left to the observer, which knows where it came from.</summary>
    internal async Task<IReadOnlySet<string>> ReadAgainAsync(IReadOnlyList<ItemRow> unread, CancellationToken ct)
    {
        LocalFacts? Look(ItemRow row)
        {
            ct.ThrowIfCancellationRequested();
            var gone = row.Base == null ? null : row.Local;
            try { return files.Read(pair, On(row, Side.Local)) ?? gone; }
            // The folder it was in is missing too. The files check the pair's own folder first, and that one missing or replaced is no IOException.
            catch (IOException e) when (LocalErrors.Missing(e.HResult)) { return gone; }
            catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException or ItemFailedException) { return row.Local!; }
        }
        var found = unread.Where(row => row.Local is { IsFolder: false, Size: < 0 }).Select(row => (Row: row, Facts: Look(row)))
            .Where(seen => seen.Facts is null ||
                seen.Facts is { IsFolder: false, Size: >= 0 } now && (seen.Row.Local!.FileId == 0 || seen.Row.Local.FileId == now.FileId)).ToArray();
        var keys = found.Select(seen => seen.Row.Key).ToHashSet();
        while (found.Length != 0)
        {
            await observed.ApplyLocalAsync(pair.Id, [.. found.Select(seen => new LocalSeen(On(seen.Row, Side.Local), seen.Facts))], null, ct);
            // The observer may have stored a change made after the look before this did, so what stands there now must be what was stored. When the
            // pair's folder went away meanwhile, this look is refused and what it seemed to show as gone is stored as unread again.
            found = [.. found.Select(seen => (seen.Row, Facts: Look(seen.Row), Stored: seen.Facts)).Where(seen => seen.Facts != seen.Stored).Select(seen => (seen.Row, seen.Facts))];
        }
        return keys;
    }
}
