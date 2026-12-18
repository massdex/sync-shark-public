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
    internal static Activity Visible { get; private set; }
    private static CancellationTokenSource polling;

    public void OnActivityStarted(Activity activity)
    {
        if (!Enter()) return;
        try { _ = UpdateCheck.Current.Run(); }
        catch (Exception error) when (UpdateCheck.Failure(error))
        {
            global::Android.Util.Log.Warn(nameof(UpdateCheck), activity.GetString(Resource.String.update_storage));
        }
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

    internal static async void Refresh(Activity activity)
    {
        polling?.Cancel();
        if (activity is null or UpdateInstallActivity) return;
        using var lifetime = polling = new CancellationTokenSource();
        UpdateCheck updates = null;
        try
        {
            updates = UpdateCheck.Current;
            // One foreground sample per second while Android reports a pending transfer.
            while (!lifetime.IsCancellationRequested && UpdateDownload.Sample(activity, updates))
                await Task.Delay(TimeSpan.FromTicks(TimeSpan.TicksPerSecond), lifetime.Token);
        }
        catch (System.OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (UpdateCheck.Failure(error)) { updates?.Display(null); }
        finally { if (polling == lifetime) polling = null; }
    }

    public void OnActivityCreated(Activity activity, Bundle state) { }
    public void OnActivityDestroyed(Activity activity) { }
    public void OnActivitySaveInstanceState(Activity activity, Bundle state) { }
}
