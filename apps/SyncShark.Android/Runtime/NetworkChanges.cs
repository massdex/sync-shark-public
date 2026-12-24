using System;
using Android.Content;
using Android.Net;

namespace SyncShark.Android.Runtime;

/// <summary>Reports that the default network or the mobile-data choice may have changed.</summary>
public sealed class NetworkChanges : BroadcastReceiver
{
    private const string SettingChanged = "io.massdex.syncshark.NETWORK_SETTING_CHANGED";
    internal Action Changed { private get; init; }

    /// <summary>Has the current network rechecked for a new mobile-data choice without waiting for a handoff.</summary>
    internal static void Announce(Context context) => context.SendBroadcast(new Intent(SettingChanged).SetPackage(context.PackageName));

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
}
