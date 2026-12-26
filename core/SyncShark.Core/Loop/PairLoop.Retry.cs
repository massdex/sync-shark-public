namespace SyncShark.Core.Loop;

// The presses on Retry whose item is still to be scanned. They live with the loop: a pair that stops forgets them, and their notices stay.
public sealed partial class PairLoop
{
    // Each pressed item once, as its row was at the press, in key order: a folder comes before what it holds.
    private readonly SortedSet<ItemRow> asked = new(Comparer<ItemRow>.Create((a, b) => string.CompareOrdinal(a.Key, b.Key)));
    // The press tried last. The next one is taken from behind it, so an item whose scan always fails holds up no other.
    private ItemRow? tried;

    /// <summary>A Retry the user pressed: every wait to try again ends, the due rows are taken now, and each of the <paramref name="unread"/> items is
    /// scanned once on both sides, a Repair of that item alone.</summary>
    public void Retry(IEnumerable<ItemRow> unread)
    {
        lock (asked)
            foreach (var row in unread)
            {
                asked.Remove(row);
                asked.Add(row);
            }
        retries.Restart();
        volume.TryNow();
        Signal();
    }

    // Scans the next pressed item that nothing has read since its press; false when there is none.
    private async Task<bool> ObservePressed(IRemoteReader reader, bool owned, CancellationTokenSource session)
    {
        while (NextPress() is { } key)
        {
            // A folder that syncs again is scanned as that range, with its choices.
            var range = current.Rules.FirstSyncs.FirstOrDefault(r => !r.Scanned && PathNames.Key(r.Path) == key);
            if (await ObserveItem(key, range, reader, owned, session)) return true;
        }
        return false;
    }

    private string? NextPress()
    {
        lock (asked)
        {
            if (asked.Max is not { } last) return null;
            // The least key behind the one tried last.
            var behind = tried == null ? null : tried with { Key = tried.Key + '\0' };
            tried = behind != null && asked.Comparer.Compare(behind, last) <= 0 ? asked.GetViewBetween(behind, last).Min : asked.Min;
            return tried!.Key;
        }
    }

    private ItemRow? TakePress(string key)
    {
        lock (asked)
        {
            if (!asked.TryGetValue(new(key, key, null, null, null, null, null, 0, null), out var press)) return null;
            asked.Remove(press);
            return press;
        }
    }

    // A press made meanwhile is the newer one and stays.
    private void KeepPress(ItemRow press) { lock (asked) asked.Add(press); }
}
