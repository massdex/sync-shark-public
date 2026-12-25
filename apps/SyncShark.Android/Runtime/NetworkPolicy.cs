using System;
using System.IO;
using System.Threading.Tasks;
using Android.Content;
using Android.Net;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using Appearance = SyncShark.Android.Screens.Appearance;

namespace SyncShark.Android.Runtime;

/// <summary>Decides from the default network and the user's permission for mobile data whether pairs may sync.</summary>
public static class NetworkPolicy
{
    // Older versions kept this file while mobile data was off.
    private const string WifiOnly = "wifi-only";
    // What the asked host has saved. The network is evaluated without waiting, so the answer is kept; each new host is asked again, and each host after a restore or a read that failed.
    private static Task<HostApi?>? asked;
    private static Task<bool>? choice;

    /// <summary>The choice in the host's settings, known once that host runs; the network is then rechecked.</summary>
    internal static Task<bool> MobileData(Context context)
    {
        var host = SyncService.Api;
        if (asked == host && choice is {} known && (!known.IsCompleted || known.IsCompletedSuccessfully)) return known;
        var read = Ask(context, Task.CompletedTask);
        asked = host;
        return read;
    }

    /// <summary>Restores saved settings, which may hold another choice. The host is asked again once <paramref name="restore"/> ends; until its answer no choice is known, so on mobile data the running pairs are held before it begins and a pair that it adds does not start.</summary>
    internal static async Task<T> Restore<T>(Context context, Func<Task<T>> restore)
    {
        await MobileData(context); // the choice of an older version goes first, so that the restored one stays
        var ended = new TaskCompletionSource();
        _ = Ask(context, ended.Task); // Read logs a failure.
        try
        {
            await SyncService.Reconciled();
            return await restore();
        }
        finally { ended.SetResult(); }
    }

    private static Task<bool> Ask(Context context, Task after)
    {
        var read = choice = Read(Path.Combine(FolderAccess.DataRoot(context), WifiOnly), after);
        var app = context.ApplicationContext!;
        read.ContinueWith(_ => NetworkChanges.Announce(app), default, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        return read;
    }

    private static async Task<bool> Read(string old, Task after)
    {
        await after;
        try
        {
            var saved = await Appearance.Saved();
            SyncService.MagicCapsule(saved);
            bool? before = File.Exists(old) ? false : null;
            // Mobile data is on until the user turns it off.
            return await Appearance.Take(saved?.MobileData, before, allowed => new HostSettings(MobileData: allowed), _ => File.Delete(old)) ?? true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            LogFiles.Result(nameof(MobileData), ApiResult.Failed, detail: RunLog.FailureTag(error));
            throw;
        }
    }

    /// <summary>Whether mobile data may be used now; not before the host has told the user's choice.</summary>
    public static bool AllowsMobileData(Context context) => MobileData(context) is { IsCompletedSuccessfully: true, Result: true };

    /// <summary>Saves the user's choice through the host and rechecks the current network without waiting for a handoff; a choice that cannot be saved changes nothing.</summary>
    public static async Task SetMobileData(Context context, bool allowed)
    {
        try
        {
            await MobileData(context); // the choice of an older version goes first, so that this one stays
            await Appearance.Send(new HostSettings(MobileData: allowed));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            LogFiles.Result(nameof(SetMobileData), ApiResult.Failed, detail: RunLog.FailureTag(error));
            throw;
        }
        choice = Task.FromResult(allowed);
        LogFiles.Result(nameof(SetMobileData), ApiResult.Ok, detail: allowed.ToString());
        NetworkChanges.Announce(context);
    }

    private static NetworkCapabilities? InternetNetwork(Context context)
    {
        var connectivity = (ConnectivityManager)context.GetSystemService(Context.ConnectivityService)!;
        var active = connectivity.ActiveNetwork;
        var caps = active == null ? null : connectivity.GetNetworkCapabilities(active);
        return caps?.HasCapability(NetCapability.Internet) == true ? caps : null;
    }

    internal static bool HasInternet(Context context) => InternetNetwork(context) != null;

    internal enum Decision { Allowed, WaitingForWifi, Offline }
    // Only mobile data is the user's to refuse; every other connection with internet (Wi-Fi, Ethernet, Bluetooth) may sync.
    internal static Decision Evaluate(bool internet, bool wifi, bool cellular, bool mobileAllowed) =>
        !internet ? Decision.Offline : cellular && !wifi && !mobileAllowed ? Decision.WaitingForWifi : Decision.Allowed;
    internal static Decision Evaluate(Context context)
    {
        var caps = InternetNetwork(context);
        return Evaluate(caps != null, caps?.HasTransport(TransportType.Wifi) == true, caps?.HasTransport(TransportType.Cellular) == true, AllowsMobileData(context));
    }
}
