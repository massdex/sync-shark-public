namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    /// <summary>Looks at unread files on the PC again and stores what can be read now, as the observer does. Returns the keys of these files;
    /// the next turn decides them. One that still cannot be read keeps its stored state, and so does a synced one that is gone, so this look never reads
    /// as a deletion. One that was never synced and is gone is stored as gone. Another file at its place is left to the observer, which knows where it came from.
    /// One that keeps changing stays unread and waits for its next try, so it does not hold up the pair.</summary>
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
        // The observer may have stored a change made after the look before this did, so what stands there now must be what was stored. When the pair's
        // folder went away meanwhile, the second look is refused and what the first seemed to show as gone is stored as unread again.
        var changing = await Changed(await Changed(found));
        if (changing.Length != 0) await Store([.. changing.Select(seen => (seen.Row, seen.Row.Local))]);
        keys.ExceptWith(changing.Select(seen => seen.Row.Key));
        return keys;

        Task Store((ItemRow Row, LocalFacts? Facts)[] seen) =>
            observed.ApplyLocalAsync(pair.Id, [.. seen.Select(s => new LocalSeen(On(s.Row, Side.Local), s.Facts))], null, ct);
        // Stores what was seen, and returns what stands there now where that is something else.
        async Task<(ItemRow Row, LocalFacts? Facts)[]> Changed((ItemRow Row, LocalFacts? Facts)[] seen)
        {
            if (seen.Length == 0) return seen;
            await Store(seen);
            return [.. seen.Select(s => (s.Row, Facts: Look(s.Row), Stored: s.Facts)).Where(s => s.Facts != s.Stored).Select(s => (s.Row, s.Facts))];
        }
    }
}
