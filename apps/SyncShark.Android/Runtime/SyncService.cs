using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using SyncShark.Cli.Shared;
using SyncShark.Host;
using Appearance = SyncShark.Android.Screens.Appearance;
using Runner = SyncShark.Host.Host;

namespace SyncShark.Android.Runtime;

/// <summary>Keeps the account endpoint available and holds only pair runners on restricted networks.</summary>
[Service(Name = "io.massdex.syncshark.SyncService", Exported = false)]
public sealed class SyncService : Service
{
    internal const string Channel = "background-sync";
    internal static SyncStatus Status { get; } = new();
    // Android makes the service and calls OnCreate first, which sets these three.
    private SyncNotification notification = null!;
    private SyncNotificationActions actions = null!;
    private NetworkChanges network = null!;
    internal static bool NotificationsAllowed(Context context)
    {
        var manager = (NotificationManager)context.GetSystemService(NotificationService)!;
        return NotificationsAllowed(manager.AreNotificationsEnabled(), manager.GetNotificationChannel(Channel)?.Importance);
    }
    internal static bool NotificationsAllowed(bool packageAllowed, NotificationImportance? importance) =>
        packageAllowed && importance.HasValue && importance != NotificationImportance.None;
    private static SyncService? current;
    private static SyncService? hosting;
    private static Runner? runner;
    private HostApi? api;
    private NetworkPolicy.Decision? applied;
    private TaskCompletionSource<HostApi?>? stopping;
    private CancellationTokenSource? release;
    private static Task reconciled = Task.CompletedTask;
    private static CancellationTokenSource? lifetime;
    /// <summary>Ends with the running host; without one it has ended already.</summary>
    internal static CancellationToken Lifetime => lifetime?.Token ?? new(canceled: true);
    /// <summary>What the host of the present service waits for before it starts or releases its runners; null while it waits for nothing.</summary>
    internal static string? StorageReason => hosting == current ? runner?.StorageReason : null;

    /// <summary>Set by the application before Android starts a service, including after process recreation.</summary>
    public static Func<Action, CancellationToken, Task<(Runner Host, HostApi Api)>> CreateHost { private get; set; } = null!;
    /// <summary>The app's own log, set by the application with <see cref="CreateHost"/>.</summary>
    internal static ILog AppLog { private get; set; } = null!;
    // The same endpoint is awaited before Android delivers OnCreate and while the runner starts.
    private static volatile TaskCompletionSource<HostApi?> endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Completes with the running endpoint, or null once the service is destroyed.</summary>
    public static Task<HostApi?> Api => endpoint.Task;

    /// <summary>Start from the visible activity, not a receiver triggered by boot or connectivity.</summary>
    public static void Open(Context context)
    {
        if (current != null) return;
        PrepareOpen();
        using var intent = new Intent(context, typeof(SyncService));
        try { context.StartForegroundService(intent); }
        catch (Java.Lang.RuntimeException error) { Fail(endpoint, error); }
    }

    private static void PrepareOpen()
    {
        if (Api.IsCompleted || endpoint == hosting?.stopping) {
            endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Status.Starting();
        }
    }

    public override void OnCreate()
    {
        base.OnCreate();
        var notifications = (NotificationManager)GetSystemService(NotificationService)!;
        notifications.CreateNotificationChannel(new NotificationChannel(Channel, GetString(Resource.String.background_sync), NotificationImportance.Low));
        PrepareOpen();
        notification = new SyncNotification(this, notifications);
        actions = new SyncNotificationActions(this, notification);
        actions.Register();
        notification.Render();
        Status.Changed += notification.Render;
        current = this;
        network = new NetworkChanges(Reconcile);
        network.Register(this);
        Reconcile();
    }

    /// <summary>Android starts the service again after it has ended the process.</summary>
    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId) => StartCommandResult.Sticky;
    /// <summary>Nothing binds to the service; the screens reach the host through <see cref="Api"/>.</summary>
    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnDestroy()
    {
        Status.Changed -= notification.Render;
        notification.Stop();
        Status.Stop();
        UnregisterReceiver(actions);
        UnregisterReceiver(network);
        var waited = StorageReason != null;
        current = null;
        if (Api.IsCompletedSuccessfully) endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
        stopping = endpoint;
        if (hosting == this) lifetime?.Cancel();
        else stopping.TrySetResult(null);
        if (waited) Status.Refresh(); // The host's own signal comes too late: no service is left that it counts for. This read ends with the endpoint.
        Reconcile();
        base.OnDestroy();
    }

    // Lifecycle and receiver callbacks run on Android's main thread. Each await resumes there;
    // rereading current state avoids queuing one start/stop operation per broadcast.
    private static async void Reconcile() => await Reconciled();

    /// <summary>Brings the host in line with the service and the network, and ends once it is: where the network forbids sync, every runner is held then. Called on the main thread only.</summary>
    internal static Task Reconciled()
    {
        if (reconciled.IsCompleted) return reconciled = Follow();
        if (current?.release != null && NetworkPolicy.Evaluate(current) != NetworkPolicy.Decision.Allowed)
            current.release.Cancel();
        return reconciled;
    }

    private static async Task Follow()
    {
        while (true) {
            if (hosting != current && hosting != null) { await StopHost(hosting); continue; }
            var service = current;
            if (service == null || Api.IsFaulted) return;
            try {
                if (hosting == null) { await StartHost(service); continue; }
                var policy = NetworkPolicy.Evaluate(service);
                if (service.applied == policy) {
                    if (endpoint.TrySetResult(service.api)) Status.Refresh();
                    return;
                }
                await service.ApplyCurrentPolicy(policy);
                // A host that has just let its runners go has read its pairs, so a status that could not read them can do so now.
                if (service.applied == NetworkPolicy.Decision.Allowed && Status.Failed) Status.Refresh();
            } catch (Exception error) when (error is not OutOfMemoryException) {
                if (service != current) { Fail(service.stopping!, error); continue; } // Its OnDestroy has set the answer it still owes.
                if (Api.IsCompleted) endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Fail(endpoint, error);
                Status.Refresh(); // Before OnDestroy ends the status, or no screen hears of the failure.
                service.StopSelf();
                return;
            }
        }
    }

    /// <summary>Reads the saved choice to show sync in the pill of an HONOR phone, and lets the notification follow it.</summary>
    internal static async Task<bool> MagicCapsule() => MagicCapsule(await Appearance.Saved());

    /// <summary>Lets the notification follow the choice in these settings, which NetworkPolicy reads for each new host and after each restore.</summary>
    internal static bool MagicCapsule(AppSettings? saved)
    {
        // Sync shows in the pill until the user turns it off.
        var shown = saved?.MagicCapsule ?? true;
        current?.notification.ShowCapsule(shown);
        return shown;
    }

    /// <summary>Lets the notification follow a new choice of status icons. Called on the main thread only.</summary>
    internal static void IconsChanged() => current?.notification.Render();

    /// <summary>Saves the user's choice through the host, then lets the notification follow it; a choice that cannot be saved changes nothing.</summary>
    internal static async Task SetMagicCapsule(bool shown)
    {
        try { await Appearance.Send(new HostSettings(MagicCapsule: shown)); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            LogFiles.Result(nameof(SetMagicCapsule), ApiResult.Failed, detail: RunLog.FailureTag(error));
            throw;
        }
        LogFiles.Result(nameof(SetMagicCapsule), ApiResult.Ok, detail: shown.ToString());
        current?.notification.ShowCapsule(shown);
    }

    private static void Fail(TaskCompletionSource<HostApi?> target, Exception error)
    {
        // Thrown here, because LogFiles.Report knows our sentences by who threw them.
        try { throw new System.ComponentModel.WarningException(global::Android.App.Application.Context.GetString(Resource.String.host_unavailable), error); }
        catch (System.ComponentModel.WarningException said) { target.TrySetException(said); }
        AppLog.Result(nameof(SyncService), LogLine.Stopped, error: error);
    }

    private async Task ApplyCurrentPolicy(NetworkPolicy.Decision policy)
    {
        using var pending = policy == NetworkPolicy.Decision.Allowed
            ? CancellationTokenSource.CreateLinkedTokenSource(Lifetime) : null;
        release = pending;
        try { await ApplyPolicy(policy, pending?.Token ?? Lifetime); }
        catch (System.OperationCanceledException) when (pending?.IsCancellationRequested == true || Lifetime.IsCancellationRequested) {
            applied = null; // The host may already have admitted part of the release.
        } finally { release = null; }
    }

    private async Task ApplyPolicy(NetworkPolicy.Decision policy, CancellationToken token)
    {
        var changed = applied != policy;
        await Task.Run(() => Hold(this, runner!, policy, token), token);
        applied = policy;
        if (changed) LogFiles.Result(nameof(NetworkPolicy), ApiResult.Ok, detail: policy.ToString());
    }

    internal static Task Hold(Context context, Runner host, NetworkPolicy.Decision policy, CancellationToken token) =>
        host.SetRunnersHeldAsync(policy != NetworkPolicy.Decision.Allowed, token,
            reason: policy switch
            {
                NetworkPolicy.Decision.WaitingForWifi => context.GetString(Resource.String.waiting_for_wifi),
                NetworkPolicy.Decision.Offline => context.GetString(Resource.String.waiting_for_network),
                _ => null
            });

    private static async Task StartHost(SyncService service)
    {
        hosting = service;
        lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        try {
            var session = await Task.Run(() => CreateHost(service.StopSelf, token));
            runner = session.Host;
            token.ThrowIfCancellationRequested();
            // Made here on the main thread, so its signals arrive there. One from a host that no longer serves is late and says nothing.
            session.Host.StorageProgress = new System.Progress<string?>(_ => { if (hosting == current && runner == session.Host) Status.Refresh(); });
            if (StorageReason != null) Status.Refresh(); // The host tried its store before anybody could listen.
            // Build membership held: the network seen before an asynchronous start cannot admit transfers afterwards.
            await service.ApplyPolicy(NetworkPolicy.Decision.Offline, token);
            await Task.Run(() => session.Host.StartAsync(token));
            service.api = session.Api;
        } catch (System.OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static async Task StopHost(SyncService service)
    {
        var stopping = service.stopping!; // A host stops only after its service's OnDestroy, which sets this.
        try {
            if (runner is {} host) await Task.Run(() => host.StopAsync(CancellationToken.None));
            stopping.TrySetResult(null);
        } catch (Exception error) when (error is not OutOfMemoryException) {
            Fail(stopping, error);
        } finally {
            lifetime?.Dispose();
            lifetime = null;
            runner = null;
            hosting = null;
        }
    }
}
