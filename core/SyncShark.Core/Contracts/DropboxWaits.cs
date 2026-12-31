namespace SyncShark.Core.Contracts;

/// <summary>Holds one pair's waits before a Dropbox request; the provider synchronizes access on the pair's activity slot.</summary>
public sealed class DropboxWaits
{
    private long begun;
    /// <summary>The waits that have not ended, the shown one first; the number tells equal ones apart.</summary>
    internal SortedSet<(PairActivityInfo Fact, long Number)> UnderWay { get; set; } =
        new(Comparer<(PairActivityInfo Fact, long Number)>.Create((a, b) => Rank(b).CompareTo(Rank(a))));
    /// <summary>The wait to show, if any.</summary>
    public PairActivityInfo? Shown => UnderWay.Min.Fact;
    /// <summary>Adds a wait and returns the action that takes it out again.</summary>
    public Action Begin(PairActivityInfo fact)
    {
        var wait = (fact, begun++);
        UnderWay.Add(wait);
        return () => UnderWay.Remove(wait);
    }
    // The wait that ends last is shown, as only then the pair goes on; Dropbox's own pause comes before
    // a plain retry. Within one second, the unit of the countdown, the first one stays.
    private static (bool, long, long) Rank((PairActivityInfo Fact, long Number) wait) =>
        (wait.Fact.Kind == PairActivityKind.WaitForDropbox,
            (wait.Fact.RetryAtUtc ?? DateTimeOffset.MaxValue).ToUnixTimeSeconds(), -wait.Number);
}
