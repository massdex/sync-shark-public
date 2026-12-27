namespace SyncShark.Dropbox;

/// <summary>One sign-in authorization attempt at a time: a newer attempt replaces the person's step
/// still in flight, and the app's own work after the person returns is bounded.</summary>
public static class SignInAttempt
{
    // 0.3.95's default bound on one authorization attempt (DropboxOAuth.RunOperations). It bounds
    // only the app's own work after the person's step; the person's time on the Dropbox page is
    // never counted.
    /// <summary>Time allowed for the app's own work after the person returns.</summary>
    public static readonly TimeSpan AuthorizationBound = new(0, 5, 0);

    // One authorization flow at a time: a newer attempt replaces the person's step still in flight,
    // so an abandoned page never blocks the next sign-in and no invisible second browser flow
    // queues behind it.
    private static readonly SemaphoreSlim AuthorizationGate = new(1, 1);
    private static readonly object ReplaceableGate = new();
    private static Attempt? replaceable;

    // One attempt's cancellation source, its bound on the app's own work, and whether that work has
    // started.
    private sealed class Attempt(CancellationTokenSource source, TimeSpan bound)
    {
        internal CancellationTokenSource Source { get; } = source;
        internal TimeSpan Bound { get; } = bound;
        internal bool OwnWork
        {
            get; set;
        }
    }

    /// <summary>Runs one authorization flow under the one-flow gate. The person's step
    /// (<paramref name="authorize"/>) takes as long as the person needs; it ends on caller
    /// cancellation or when a newer attempt replaces it. The app's own work after it is bounded
    /// from <see cref="PersonReturned"/>, which an authorizer calls at its verified return and
    /// which runs at the latest when <paramref name="authorize"/> completes. Any other ending of
    /// ours is a <see cref="SignInFailedException"/> naming its reason; the gate is freed for the
    /// next attempt either way. <paramref name="clock"/> times the bound.</summary>
    // One function: one cancellation source serves replacement, bound and caller, and leaves its slot last.
    public static async Task<T> RunAuthorizationAttemptAsync<TGrant, T>(CancellationToken ct,
        TimeSpan bound,
        Func<CancellationToken, Task<TGrant>> authorize,
            Func<TGrant, CancellationToken, Task<T>> complete, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(authorize, nameof(authorize));
        ArgumentNullException.ThrowIfNull(complete, nameof(complete));
        using var source = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock
            ?? TimeProvider.System);
        using var caller = ct.UnsafeRegister(static state =>
            ((CancellationTokenSource)state!).Cancel(), source);
        var attempt = new Attempt(source, bound);
        // Cancel under the lock: a replaced source leaves the slot before it is disposed, so it is
        // never cancelled after disposal.
        lock (ReplaceableGate)
        {
            replaceable?.Source.Cancel();
            replaceable = attempt;
        }
        try
        {
            await AuthorizationGate.WaitAsync(source.Token);
            try
            {
                var grant = await authorize(source.Token);
                PersonReturned(source.Token);
                source.Token.ThrowIfCancellationRequested();
                return await complete(grant, source.Token);
            }
            finally
            {
                AuthorizationGate.Release();
            }
        }
        catch (OperationCanceledException error) when (!ct.IsCancellationRequested)
        {
            // Our own cancellation is the bound or a newer attempt; any other is the platform
            // ending the person's step.
            throw new SignInFailedException(!source.IsCancellationRequested
                ? TextKey.SignInCancelled
                : attempt.OwnWork ? TextKey.SignInTimedOut : TextKey.SignInReplaced, error);
        }
        finally { lock (ReplaceableGate) { if (replaceable == attempt) replaceable = null; } }
    }

    /// <summary>Ends the person's step of the attempt that owns <paramref name="attempt"/>: a newer
    /// attempt can no longer replace it and the bound on the app's own work starts. Later calls for
    /// the same attempt change nothing.</summary>
    internal static void PersonReturned(CancellationToken attempt)
    {
        lock (ReplaceableGate)
        {
            if (replaceable is not { } current || current.Source.Token != attempt)
                return;
            replaceable = null;
            current.OwnWork = true;
            current.Source.CancelAfter(current.Bound);
        }
    }
}
