using System;
using System.IO;
using Android.Content;
using Android.Net;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Runtime;

/// <summary>Observes the default network and the user's permission to sync over mobile data.</summary>
public sealed class NetworkPolicy : BroadcastReceiver
{
    private const string WifiOnly = "wifi-only";
    private const string SettingChanged = "io.massdex.syncshark.NETWORK_SETTING_CHANGED";
    internal Action Changed { private get; init; }

    private static string WifiOnlyPath(Context context) => Path.Combine(FolderAccess.DataRoot(context), WifiOnly);

    /// <summary>Reads the setting shown on the Settings screen.</summary>
    public static bool AllowsMobileData(Context context) =>
        !File.Exists(WifiOnlyPath(context));

    /// <summary>Persists the user's choice and rechecks the current network without waiting for a handoff.</summary>
    public static void SetMobileData(Context context, bool allowed)
    {
        var path = WifiOnlyPath(context);
        if (allowed) File.Delete(path);
        else File.Create(path).Dispose();
        context.SendBroadcast(new Intent(SettingChanged).SetPackage(context.PackageName));
    }

    internal void Register(Context context)
    {
        // CONNECTIVITY_ACTION is still delivered to dynamically registered receivers, including on API 24+.
        var filter = new IntentFilter(ConnectivityManager.ConnectivityAction);
        filter.AddAction(SettingChanged);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            context.RegisterReceiver(this, filter, ReceiverFlags.NotExported);
        else
            context.RegisterReceiver(this, filter);
    }

    /// <summary>Connectivity broadcasts are invalidations, not authoritative snapshots.</summary>
    public override void OnReceive(Context context, Intent intent) => Changed();

    private static NetworkCapabilities InternetNetwork(Context context)
    {
        var connectivity = (ConnectivityManager)context.GetSystemService(Context.ConnectivityService);
        var active = connectivity.ActiveNetwork;
        var caps = active == null ? null : connectivity.GetNetworkCapabilities(active);
        return caps?.HasCapability(NetCapability.Internet) == true ? caps : null;
    }

    internal static bool HasInternet(Context context) => InternetNetwork(context) != null;

    internal static bool WaitingForWifi(Context context) => !AllowsMobileData(context) && InternetNetwork(context) is {} caps &&
        !caps.HasTransport(TransportType.Wifi) && caps.HasTransport(TransportType.Cellular);

    internal static bool CanSync(Context context)
    {
        var caps = InternetNetwork(context);
        return caps != null && (caps.HasTransport(TransportType.Wifi) || (AllowsMobileData(context) && caps.HasTransport(TransportType.Cellular)));
    }
}
