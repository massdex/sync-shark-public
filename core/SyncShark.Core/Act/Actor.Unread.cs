namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    /// <summary>Looks at unread files on the PC again and stores what can be read now, as the observer does. Returns the keys of these files;
    /// the next turn decides them. A file that is gone or still cannot be read keeps its stored state, so this look never reads as a deletion.</summary>
    internal async Task<IReadOnlySet<string>> ReadAgainAsync(IReadOnlyList<ItemRow> unread, CancellationToken ct)
    {
        LocalFacts Look(ItemRow row)
        {
            ct.ThrowIfCancellationRequested();
            try { return files.Read(pair, On(row, Side.Local)) ?? row.Local!; }
            catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException or ItemFailedException) { return row.Local!; }
        }
        var found = unread.Where(row => row.Local is { IsFolder: false, Size: < 0 }).Select(row => (Row: row, Facts: Look(row)))
            .Where(seen => seen.Facts is { IsFolder: false, Size: >= 0 }).ToArray();
        var keys = found.Select(seen => seen.Row.Key).ToHashSet();
        while (found.Length != 0)
        {
            await observed.ApplyLocalAsync(pair.Id, [.. found.Select(seen => new LocalSeen(On(seen.Row, Side.Local), seen.Facts))], null, ct);
            // The observer may have stored a change made after the look before this did, so what stands there now must be what was stored.
            found = [.. found.Select(seen => (seen.Row, Facts: Look(seen.Row), Stored: seen.Facts)).Where(seen => seen.Facts != seen.Stored).Select(seen => (seen.Row, seen.Facts))];
        }
        return keys;
    }
}
