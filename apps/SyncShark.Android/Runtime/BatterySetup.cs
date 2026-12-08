using System;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;

namespace SyncShark.Android.Runtime;

/// <summary>Owns first-run battery guidance and the battery restriction Android can report to Main.</summary>
public static class BatterySetup
{
    private const string Preferences = "battery-setup";
    private const string Seen = "guidance-seen";
    private const string Title = "Background sync";
    public const string Warning = "Battery optimisation is on. Set Sync Shark battery use to Unrestricted for background sync.";
    private const string Guidance = "Open app settings, select Battery and set battery use to Unrestricted.";
    private const string Manual = " In Settings > Battery > App launch, find Sync Shark, turn off Manage automatically, and enable Auto-launch, Secondary launch and Run in background.";
    private const string Open = "Open app settings";
    private const string Done = "Done";

    /// <summary>Reads Android's exemption, never the unreadable manufacturer launch switches.</summary>
    public static bool ShouldWarn(Context context) => OperatingSystem.IsAndroidVersionAtLeast(23) &&
        !((PowerManager)context.GetSystemService(Context.PowerService)).IsIgnoringBatteryOptimizations(context.PackageName);

    /// <summary>Shows the setup until the user acknowledges it or opens settings.</summary>
    public static void ShowFirstRun(Activity activity)
    {
        var prefs = activity.GetSharedPreferences(Preferences, FileCreationMode.Private);
        if (prefs.GetBoolean(Seen, false)) return;
        bool manual = IsManualBrand(Build.Manufacturer) || IsManualBrand(Build.Brand);
        new AlertDialog.Builder(activity).SetTitle(Title).SetMessage(manual ? Guidance + Manual : Guidance)
            .SetPositiveButton(Open, (_, _) => {
                activity.StartActivity(new Intent(Settings.ActionApplicationDetailsSettings,
                    global::Android.Net.Uri.FromParts("package", activity.PackageName, null)));
                prefs.Edit().PutBoolean(Seen, true).Apply();
            })
            .SetNegativeButton(Done, (_, _) => prefs.Edit().PutBoolean(Seen, true).Apply()).Show();
    }

    private static bool IsManualBrand(string brand) => string.Equals(brand, "HONOR", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(brand, "HUAWEI", StringComparison.OrdinalIgnoreCase);
}
