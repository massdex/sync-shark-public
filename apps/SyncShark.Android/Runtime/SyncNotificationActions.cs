using Android.App;
using Android.Content;
using AndroidX.Core.Content;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using ScreenHost = SyncShark.Android.Screens.ScreenHost;

namespace SyncShark.Android.Runtime;

/// <summary>Receives explicit shade commands only during the live service lifetime.</summary>
internal sealed class SyncNotificationActions(SyncService service) : BroadcastReceiver
{
    internal const string Pause = "io.massdex.syncshark.PAUSE_ALL";
    internal const string Resume = "io.massdex.syncshark.RESUME_ALL";
    internal const string Quit = "io.massdex.syncshark.QUIT";

    internal void Register()
    {
        using var filter = new IntentFilter(Quit);
        filter.AddAction(Pause); filter.AddAction(Resume);
        ContextCompat.RegisterReceiver(service, this, filter, ContextCompat.ReceiverNotExported);
    }

    /// <summary>Stops the app synchronously or sends one all-pairs command to the current endpoint.</summary>
    public override async void OnReceive(Context context, Intent intent)
    {
        if (intent.Action == Quit) {
            var manager = (ActivityManager)service.GetSystemService(Context.ActivityService);
            foreach (var task in manager.AppTasks) task.FinishAndRemoveTask();
            service.StopSelf();
            return;
        }
        var token = SyncService.Lifetime;
        var send = new ScreenHost(token).Bind<SetPaused>(ScreenHost.Method(CommandKeys.Pause));
        try { await send(new SetPaused(intent.Action == Pause)); }
        catch (System.OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (System.ComponentModel.WarningException) { } // SyncService.Fail already reported the endpoint failure.
    }
}
