using Android.App;
using Android.Content;
using AndroidX.Core.Content;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using ScreenHost = SyncShark.Android.Screens.ScreenHost;

namespace SyncShark.Android.Runtime;

/// <summary>Receives explicit shade commands only during the live service lifetime.</summary>
internal sealed class SyncNotificationActions(SyncService service, SyncNotification notification) : BroadcastReceiver
{
    private SetPaused? latest;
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
    public override async void OnReceive(Context? context, Intent? intent)
    {
        if (intent!.Action == Quit) {
            LogFiles.Result(nameof(Quit), LogFiles.Requested);
            var manager = (ActivityManager)service.GetSystemService(Context.ActivityService)!;
            foreach (var task in manager.AppTasks!) task.FinishAndRemoveTask();
            service.StopSelf();
            return;
        }
        var token = SyncService.Lifetime;
        var send = new ScreenHost(token).Bind<SetPaused>(ScreenHost.Method(CommandKeys.Pause));
        var command = latest = new SetPaused(intent.Action == Pause);
        ApiResult reply;
        try { reply = await send(command); }
        catch (System.OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (System.ComponentModel.WarningException) { reply = new(ApiResult.Failed); }
        // Equal commands can finish out of order. Only the latest tap owns the message.
        if (token.IsCancellationRequested || !ReferenceEquals(command, latest)) return;
        notification.Outcome(reply.IsOk() ? null : reply.Status == ApiResult.Unknown
            ? command.Paused ? Resource.String.notification_pause_unknown : Resource.String.notification_resume_unknown
            : command.Paused ? Resource.String.notification_pause_failed : Resource.String.notification_resume_failed);
    }
}
