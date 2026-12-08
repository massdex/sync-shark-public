using System;
using Android.Content;
using Android.Net;

namespace SyncShark.Android.Runtime;

/// <summary>Observes the default network and the user's permission to sync over mobile data.</summary>
public sealed class NetworkPolicy : BroadcastReceiver
{
    private const string Preferences = "sync-network";
    private const string MobileData = "allow-mobile-data";
    private const bool DefaultMobileData = false;
    private const string SettingChanged = "io.massdex.syncshark.NETWORK_SETTING_CHANGED";
    internal Action Changed { private get; init; }

    /// <summary>Reads the setting shown on the Settings screen.</summary>
    public static bool AllowsMobileData(Context context) =>
        context.GetSharedPreferences(Preferences, FileCreationMode.Private).GetBoolean(MobileData, DefaultMobileData);

    /// <summary>Persists the user's choice and rechecks the current network without waiting for a handoff.</summary>
    public static void SetMobileData(Context context, bool allowed)
    {
        context.GetSharedPreferences(Preferences, FileCreationMode.Private).Edit().PutBoolean(MobileData, allowed).Apply();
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

    internal static bool CanSync(Context context)
    {
        var connectivity = (ConnectivityManager)context.GetSystemService(Context.ConnectivityService);
        if (!OperatingSystem.IsAndroidVersionAtLeast(23)) {
            var info = connectivity.ActiveNetworkInfo;
            return info?.IsConnected == true && (info.Type == ConnectivityType.Wifi ||
                (AllowsMobileData(context) && info.Type == ConnectivityType.Mobile));
        }
        var active = connectivity.ActiveNetwork;
        var caps = active == null ? null : connectivity.GetNetworkCapabilities(active);
        return caps != null && caps.HasCapability(NetCapability.Internet) &&
            (caps.HasTransport(TransportType.Wifi) || (AllowsMobileData(context) && caps.HasTransport(TransportType.Cellular)));
    }
}
