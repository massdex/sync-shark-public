namespace SyncShark.Android.Tests;

/// <summary>Bounds one test wait by its own quiet period and names the stage that did not finish.</summary>
internal static class StageLimit
{
    // A budget shared by unrelated steps expires in whichever step happens to run last and hides the one that stalled.
    internal static async Task<T> Run<T>(string stage, Func<CancellationToken, Task<T>> wait)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        try { return await wait(limit.Token); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            global::Android.Util.Log.Error("SyncTests", "Timed out: " + stage);
            throw new TimeoutException(stage);
        }
    }

    internal static Task Run(string stage, Func<CancellationToken, Task> wait) =>
        Run(stage, async token => { await wait(token); return true; });
}
