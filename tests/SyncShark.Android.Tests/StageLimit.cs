namespace SyncShark.Android.Tests;

/// <summary>Bounds one test wait by its own <see cref="Check.HangLimit"/> and names the stage that did not finish.</summary>
internal static class StageLimit
{
    // A budget shared by unrelated steps expires in whichever step happens to run last and hides the one that stalled.
    internal static async Task<T> Run<T>(string stage, Func<CancellationToken, Task<T>> wait)
    {
        using var limit = new CancellationTokenSource(Check.HangLimit);
        try { return await wait(limit.Token); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            global::Android.Util.Log.Error("SyncTests", "Timed out: " + stage);
            throw new TimeoutException(stage);
        }
    }

    internal static Task Run(string stage, Func<CancellationToken, Task> wait) =>
        Run(stage, async token => { await wait(token); return true; });

    internal static Task Until(string stage, Func<bool> reached) => Run(stage, async token => {
        while (!reached()) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
    });

    /// <summary>Holds the caller until a call of Android that knows no limit returns. At the limit only this wait ends: the call keeps its background thread until Android lets it go or the process ends.</summary>
    internal static T Block<T>(string stage, Func<T> call) => Run(stage, token => Task.Run(call).WaitAsync(token)).GetAwaiter().GetResult();
}
