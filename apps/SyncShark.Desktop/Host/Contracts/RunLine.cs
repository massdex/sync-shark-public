namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>One readable line of a run, with the host's sequence number for ordering and deduplication.</summary>
public sealed record RunLine(long Sequence, string Text, bool IsPerFile = false)
{
    /// <summary>Insert an unseen sequence at its ordered position in the existing collection.</summary>
    internal bool InsertInto<T>(IList<T> rows, Func<T, int> compare, Func<T> row)
    {
        int low = 0, high = rows.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2, order = compare(rows[middle]);
            if (order == 0) return false;
            if (order < 0) low = middle + 1; else high = middle;
        }
        rows.Insert(low, row());
        return true;
    }
}
