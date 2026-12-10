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
    private const int NotificationRequest = 1;

    /// <summary>Returns the battery warning for Main in the current locale.</summary>
    public static string Warning(Context context) => context.GetString(Resource.String.battery_warning);

    /// <summary>Reads Android's exemption, never the unreadable manufacturer launch switches.</summary>
    public static bool ShouldWarn(Context context) =>
        !((PowerManager)context.GetSystemService(Context.PowerService)).IsIgnoringBatteryOptimizations(context.PackageName);

    /// <summary>Offers notification permission and battery setup once; Settings remains available.</summary>
    public static void ShowFirstRun(Activity activity)
    {
        var seen = Path.Combine(FolderAccess.DataRoot(activity), Seen);
        if (File.Exists(seen)) return;
        File.Create(seen).Dispose();
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications)
            == global::Android.Content.PM.Permission.Granted) { ShowGuidance(activity); return; }
        new AlertDialog.Builder(activity).SetTitle(Resource.String.background_sync).SetMessage(Resource.String.notification_reason)
            .SetPositiveButton(Resource.String.continue_setup, (_, _) => {
                ShowGuidance(activity);
                activity.RequestPermissions(new[] { global::Android.Manifest.Permission.PostNotifications }, NotificationRequest);
            })
            .SetNegativeButton(Resource.String.not_now, (_, _) => ShowGuidance(activity)).Show();
    }

    /// <summary>Opens the system's per-app notification controls, including after a denial.</summary>
    internal static void OpenNotifications(Activity activity) => activity.StartActivity(
        new Intent(Settings.ActionAppNotificationSettings).PutExtra(Settings.ExtraAppPackage, activity.PackageName));

    internal static void ShowGuidance(Activity activity)
    {
        bool manual = IsManualBrand(Build.Manufacturer) || IsManualBrand(Build.Brand);
        string guidance = activity.GetString(Resource.String.battery_guidance);
        if (manual) guidance += System.Environment.NewLine + System.Environment.NewLine + activity.GetString(Resource.String.manual_launch_steps);
        new AlertDialog.Builder(activity).SetTitle(Resource.String.background_sync).SetMessage(guidance)
            .SetPositiveButton(Resource.String.open_app_settings, (_, _) => activity.StartActivity(new Intent(Settings.ActionApplicationDetailsSettings,
                global::Android.Net.Uri.FromParts("package", activity.PackageName, null))))
            .SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
    }

    private static bool IsManualBrand(string brand) => string.Equals(brand, "HONOR", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(brand, "HUAWEI", StringComparison.OrdinalIgnoreCase);
}
