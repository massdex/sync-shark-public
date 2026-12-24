#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.OS;

namespace SyncShark.Android.Update;

/// <summary>Counts overlapping starts, so activity navigation does not look like returning to the app.</summary>
internal sealed class UpdateForeground : Java.Lang.Object, Application.IActivityLifecycleCallbacks
{
    private int started;
    private bool changing;
    internal static Activity? Visible { get; private set; }
    private static CancellationTokenSource? polling;

    public async void OnActivityStarted(Activity activity)
    {
        if (!Enter()) return;
        // Before the first resume of this start reads the selection; after an upgrade this is the new version's first start.
        try { UpdateDownload.ClearLeftovers(UpdateSelection.Current); }
        catch (Exception error) when (UpdateFailure.Explains(error)) { UpdateFailure.Log(nameof(UpdateDownload.ClearLeftovers), error); }
        try { await UpdateCheck.Current.Run(); }
        catch (Exception error) when (UpdateFailure.Explains(error)) { UpdateFailure.Log(nameof(UpdateCheck), error); }
    }

    internal bool Enter()
    {
        var foreground = started++ == 0 && !changing;
        changing = false;
        return foreground;
    }

    public void OnActivityStopped(Activity activity) => Leave(activity.IsChangingConfigurations);
    internal void Leave(bool recreating)
    {
        if (--started == 0) changing = recreating;
    }

    public void OnActivityResumed(Activity activity) => Refresh(Visible = activity);
    public void OnActivityPaused(Activity activity)
    {
        if (Visible == activity) Refresh(Visible = null);
    }

    internal static async void Refresh(Activity? activity)
    {
        polling?.Cancel();
        if (activity is null or UpdateInstallActivity) return;
        using var lifetime = polling = new CancellationTokenSource();
        try { await Follow(activity, UpdateSelection.Current, lifetime.Token); }
        catch (System.OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (UpdateFailure.Explains(error)) { UpdateFailure.Log(nameof(Follow), error); }
        finally { if (polling == lifetime) polling = null; }
    }

    // One foreground sample per second while Android reports a pending transfer.
    // A read that fails is a sample without data, judged like any other against the job it was taken for.
    private static async Task Follow(Activity activity, UpdateSelection updates, CancellationToken token)
    {
        while (updates.State.Job is { Failed: false } job)
        {
            UpdateDownloadState? row = null;
            try { row = await Task.Run(() => UpdateDownload.Read(job), token); }
            catch (Exception error) when (error is not System.OperationCanceledException && UpdateFailure.Explains(error)) { UpdateFailure.Log(nameof(Follow), error); }
            token.ThrowIfCancellationRequested();
            var sample = row?.Measure(updates.Progress) ?? UpdateDownloadState.Unavailable(job);
            if (!updates.Display(job, sample)) continue;
            if (row?.Status == DownloadStatus.Failed)
            {
                UpdateDownload.Fail(updates, job, row.Reason);
                return;
            }
            if (updates.Launch(job, sample)) activity.StartActivity(UpdateInstallActivity.For(activity, job.Id));
            if (!sample.Pending) return;
            await Task.Delay(TimeSpan.FromTicks(TimeSpan.TicksPerSecond), token);
        }
    }

    public void OnActivityCreated(Activity activity, Bundle? state) { }
    public void OnActivityDestroyed(Activity activity) { }
    public void OnActivitySaveInstanceState(Activity activity, Bundle state) { }
}
