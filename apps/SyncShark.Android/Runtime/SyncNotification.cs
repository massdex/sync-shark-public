using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.OS;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Entry = (SyncShark.Host.Presentation.TrayState State, bool? Resume, int? Failure, bool Promote);

namespace SyncShark.Android.Runtime;

/// <summary>Updates the one quiet foreground entry only when its text, its actions or its place in the pill of an HONOR phone change.</summary>
internal sealed class SyncNotification(SyncService service, NotificationManager manager)
{
    // Android requires a nonzero foreground ID; the service owns one entry.
    private const int Id = 1;
    // A five-second gap avoids Android shedding a burst's last update. Handler uses uptime.
    private const long PostSpacingMs = 5_000;
    // Android's names for the request to show a running notification in the status bar, and for the short text there.
    private const string RequestPromotedOngoing = "android.requestPromotedOngoing", ShortCriticalText = "android.shortCriticalText";
    private readonly Handler handler = new(Looper.MainLooper!);
    private long nextPost;
    private Entry? posted, pending;
    // Off until the host has told the user's choice, so that nobody who turned the pill off sees it at a start.
    private bool pill;

    internal void Render(System.Exception? _ = null)
    {
        var status = SyncService.Status;
        Render(Project(status.State, status.Items, (pending ?? posted)?.Failure, BatterySetup.IsHonor, pill));
    }

    internal void ShowCapsule(bool shown)
    {
        pill = shown;
        Render();
    }

    /// <summary>What the entry shows. Any working pair asks for the pill, whatever state the other pairs give the text.</summary>
    internal static Entry Project(TrayState state, IReadOnlyList<PairInfo>? pairs, int? failure, bool isHonor, bool shown) =>
        (state, pairs is { Count: > 0 } ? PairStateMapper.AllPaused(pairs) : (bool?)null, failure,
            isHonor && shown && pairs?.Any(pair => PairStateMapper.Map([pair]) == TrayState.Working) == true);

    internal void Outcome(int? failure)
    {
        if ((pending ?? posted) is not {} desired) return;
        desired.Failure = failure;
        Render(desired);
    }

    private void Render(Entry desired)
    {
        if (posted == desired) {
            CancelPending();
        } else if (SystemClock.UptimeMillis() >= nextPost) {
            CancelPending();
            Post(desired);
        } else {
            // Replacing the value must not move the deadline.
            if (pending == null) handler.PostAtTime(PostPending, nextPost);
            pending = desired;
        }
    }

    private void PostPending()
    {
        if (pending is not {} latest) return;
        pending = null;
        Post(latest);
    }

    private void CancelPending()
    {
        if (pending == null) return;
        handler.RemoveCallbacksAndMessages(null);
        pending = null;
    }

    internal void Stop()
    {
        CancelPending();
        handler.Dispose();
    }

    private void Post(Entry desired)
    {
        using var entry = Build(service, desired);
        if (posted == null) service.StartForeground(Id, entry);
        else manager.Notify(Id, entry);
        posted = desired;
        nextPost = SystemClock.UptimeMillis() + PostSpacingMs;
    }

    internal static Notification Build(Context service, Entry desired)
    {
        using var open = new Intent(service, typeof(Screens.Main)).SetAction(Intent.ActionMain)
            .AddCategory(Intent.CategoryLauncher).AddFlags(ActivityFlags.NewTask);
        using var tap = PendingIntent.GetActivity(service, 0, open, PendingIntentFlags.Immutable);
        using var builder = new Notification.Builder(service, SyncService.Channel);
        builder.SetContentTitle(service.GetString(Resource.String.app_name)).SetContentIntent(tap)
            .SetSmallIcon(global::Android.Resource.Drawable.StatNotifySync).SetOngoing(true).SetOnlyAlertOnce(true);
        var text = PairStateMapper.StateText(desired.State);
        if (desired.Failure is int failure) {
            var message = service.GetString(failure);
            using var style = new Notification.BigTextStyle();
            builder.SetStyle(style.BigText(string.Format(service.GetString(Resource.String.notification_status_failure_expanded), text, message)));
            text = string.Format(service.GetString(Resource.String.notification_status_failure), text, message);
        }
        builder.SetContentText(text);
        if (desired.Resume is bool paused) Add(paused ? SyncNotificationActions.Resume : SyncNotificationActions.Pause,
            service.GetString(paused ? Resource.String.notification_resume_all : Resource.String.notification_pause_all));
        Add(SyncNotificationActions.Quit, ClientText.Get(ClientKey.Quit));
        if (desired.Promote) {
            using var icon = global::Android.Graphics.Drawables.Icon.CreateWithResource(service, Resource.Mipmap.ic_launcher);
            using var request = new Bundle();
            request.PutBoolean(RequestPromotedOngoing, true);
            request.PutString(ShortCriticalText, PairStateMapper.StateText(TrayState.Working));
            builder.SetCategory(Notification.CategoryService).SetVisibility(NotificationVisibility.Public).SetShowWhen(false).SetLargeIcon(icon).AddExtras(request);
        }
        return builder.Build();

        void Add(string action, string label)
        {
            using var intent = new Intent(action).SetPackage(service.PackageName);
            using var send = PendingIntent.GetBroadcast(service, 0, intent, PendingIntentFlags.Immutable);
            using var button = new Notification.Action.Builder((global::Android.Graphics.Drawables.Icon?)null, label, send);
            builder.AddAction(button.Build());
        }
    }
}
