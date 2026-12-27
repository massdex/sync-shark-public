namespace SyncShark.Core.Contracts;

/// <summary>How the engine learns about local changes. One observer serves the pairs on its volume: it records what it sees
/// to the store between walks, and a walk reads one pair's tree completely or reports what it could not read.</summary>
public interface ILocalObserver : IAsyncDisposable
{
    /// <summary>True when the platform keeps no change journal, so every pair start walks the local side; that walk alone
    /// does not call for a Dropbox listing.</summary>
    bool WalksEveryStart { get; }

    /// <summary>How far changes exist now; a later <see cref="CaughtUp"/> or <see cref="ReachedAsync"/> compares against it.
    /// A walk takes its start here before it reads anything, so an observer without a change journal keeps every change from
    /// this point, the walk's folders included, until <see cref="AttachAsync"/> records it.</summary>
    JournalPosition Head();

    /// <summary>Whether the pair's observation has recorded every change up to <paramref name="head"/>.</summary>
    bool CaughtUp(string pairId, JournalPosition head);

    /// <summary>Completes when the pair's observation has recorded every change up to <paramref name="head"/>, or when its observation
    /// fails or stops first; <see cref="CaughtUp"/> tells which.</summary>
    Task ReachedAsync(string pairId, JournalPosition head);

    /// <summary>True while observation is failing (waiting to retry) or has stopped, so a wait would not end on progress.</summary>
    bool Stalled => false;

    /// <summary>A pressed Retry: an observer that waits to retry tries at once, and its waits start again from the shortest step.</summary>
    void TryNow() { }

    /// <summary>Starts recording the pair's changes from <paramref name="start"/>, after the walk that took it has been stored, so a
    /// change made while the walk ran is recorded over the walk's facts. A pair is attached again after each range walk
    /// of a running session; that attachment continues the existing one from the earlier of the walk's start and the position the
    /// pair last recorded, so a change already seen but not yet recorded is never skipped. <paramref name="changed"/> wakes the pair;
    /// <paramref name="repair"/> reports lost observation, including changes after <paramref name="start"/> the observer did not keep,
    /// with its cause and the native error code where there is one.
    /// When supplied, <paramref name="stillLinked"/> must confirm the link before an absence is recorded.
    /// The result reads whether recording stopped on a full volume.</summary>
    Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string, int?> repair,
        CancellationToken ct, Func<bool>? stillLinked = null, Action<string, long, bool>? reconcile = null);

    /// <summary>Stops recording the pair's changes.</summary>
    void Detach(string pairId);

    /// <summary>Runs the observer until cancelled or disposed.</summary>
    Task RunAsync(CancellationToken ct);

    /// <summary>Walks the pair's tree, or the selected folder <paramref name="rangeRoot"/>, under the pair's recorded root identity. One that is
    /// gone, or is no folder that can be read, has nothing to list; an observer that looks into unread folders for what was moved there does so then too.</summary>
    IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, LocalSeen? rangeRoot, CancellationToken ct,
        bool owned = false, Action<string, long, bool>? reconcile = null);

    /// <summary>Reads <paramref name="path"/> itself. Null facts prove absence; a null result supplies no evidence.</summary>
    LocalSeen? ReadRangeRoot(PairDef pair, string path, bool owned, PathScope scope, Action<string, long, bool>? reconcile);
}
