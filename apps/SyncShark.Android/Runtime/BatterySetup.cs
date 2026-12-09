using System;
using System.IO;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Runtime;

/// <summary>Owns first-run battery guidance and the battery restriction Android can report to Main.</summary>
public static class BatterySetup
{
    private const string Seen = "guidance-seen";
    private const string Done = "Done";

    /// <summary>Returns the battery warning for Main in the current locale.</summary>
    public static string Warning(Context context) => context.GetString(Resource.String.battery_warning);

    /// <summary>Reads Android's exemption, never the unreadable manufacturer launch switches.</summary>
    public static bool ShouldWarn(Context context) =>
        !((PowerManager)context.GetSystemService(Context.PowerService)).IsIgnoringBatteryOptimizations(context.PackageName);

    /// <summary>Shows the setup until the user acknowledges it or opens settings.</summary>
    public static void ShowFirstRun(Activity activity)
    {
        var seen = Path.Combine(FolderAccess.DataRoot(activity), Seen);
        if (File.Exists(seen)) return;
        bool manual = IsManualBrand(Build.Manufacturer) || IsManualBrand(Build.Brand);
        string guidance = activity.GetString(Resource.String.battery_guidance);
        if (manual) guidance += activity.GetString(Resource.String.battery_manual_guidance);
        new AlertDialog.Builder(activity).SetTitle(Resource.String.background_sync).SetMessage(guidance)
            .SetPositiveButton(Resource.String.open_app_settings, (_, _) => {
                activity.StartActivity(new Intent(Settings.ActionApplicationDetailsSettings,
                    global::Android.Net.Uri.FromParts("package", activity.PackageName, null)));
                File.Create(seen).Dispose();
            })
            .SetNegativeButton(Done, (_, _) => File.Create(seen).Dispose()).Show();
    }

    private static bool IsManualBrand(string brand) => string.Equals(brand, "HONOR", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(brand, "HUAWEI", StringComparison.OrdinalIgnoreCase);
}
