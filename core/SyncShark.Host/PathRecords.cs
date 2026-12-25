namespace SyncShark.Host;

/// <summary>One record for each folder in the order they were saved, found by the folder without reading the records of other folders.</summary>
internal sealed class PathRecords<T> where T : class
{
    private readonly SortedSet<(string Key, int Place, T? Record)> records = new(Comparer<(string Key, int Place, T? Record)>.Create((a, b) => string.CompareOrdinal(a.Key, b.Key)));
    private readonly Func<T, string> path;
    private int added;

    internal PathRecords(IEnumerable<T> saved, Func<T, string> path)
    {
        this.path = path;
        foreach (var record in saved) Add(record);
    }
    /// <summary>Every record, in the order they were added.</summary>
    internal T[] All => InOrder(records);

    /// <summary>Adds a record; a folder that has one keeps it.</summary>
    internal void Add(T record) => records.Add((PathNames.Key(path(record)), added++, record));
    internal T? At(string key) => records.TryGetValue((key, 0, null), out var hit) ? hit.Record : null;
    /// <summary>The record of the folder, otherwise of the nearest folder above it that has one.</summary>
    internal T? Nearest(string key) => At(key) ?? PathNames.Ancestors(key).Select(At).FirstOrDefault(record => record != null);
    /// <summary>The records of the folder and of what is in it, as they are now.</summary>
    internal T[] Within(string key)
    {
        var (low, high) = PathNames.DescendantBounds(key);
        var under = records.GetViewBetween((low, 0, null), (high, 0, null)).Where(r => PathNames.IsUnderKey(r.Key, key));
        return InOrder(records.TryGetValue((key, 0, null), out var own) ? under.Append(own) : under);
    }
    internal void Remove(T record) => records.Remove((PathNames.Key(path(record)), 0, null));
    internal T[] RemoveWithin(string key) { var within = Within(key); foreach (var record in within) Remove(record); return within; }

    private static T[] InOrder(IEnumerable<(string Key, int Place, T? Record)> found) => [.. found.OrderBy(r => r.Place).Select(r => r.Record!)];
}
