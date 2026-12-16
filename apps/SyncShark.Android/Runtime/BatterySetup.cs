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
    // Correlates the activity's single notification permission request with its Android result.
    private const int NotificationRequest = 1;

    /// <summary>Reads Android's exemption, never the unreadable manufacturer launch switches.</summary>
    public static bool ShouldWarn(Context context) =>
        !((PowerManager)context.GetSystemService(Context.PowerService)).IsIgnoringBatteryOptimizations(context.PackageName);

    /// <summary>Offers notification permission and battery setup once; Settings remains available.</summary>
    public static void ShowFirstRun(Activity activity)
    {
        if (File.Exists(Marker(activity))) return;
        if (!NeedsPermission(activity)) { ShowGuidance(activity, () => Answer(activity)); return; }
        Screens.DetailSheet.Confirmation(activity).SetTitle(Resource.String.background_sync).SetMessage(Resource.String.notification_reason)
            .SetPositiveButton(Resource.String.continue_setup, (_, _) => Request(activity))
            .SetNegativeButton(Resource.String.not_now, (_, _) => { if (Answer(activity)) ShowGuidance(activity); }).Show();
    }

    internal static string Marker(Context context) => Path.Combine(FolderAccess.DataRoot(context), Seen);
    private const string Denied = "denied";
    private static bool Answer(Activity activity, string value = "")
    {
        try { File.WriteAllText(Marker(activity), value); return true; }
        catch (Exception e) when (SyncShark.Core.Contracts.LocalErrors.IsManagedIoFailure(e)) {
            Screens.DetailSheet.Confirmation(activity).SetMessage(Resource.String.storage_operation_failed)
                .SetPositiveButton(Resource.String.close, (_, _) => { }).Show();
            return false;
        }
    }
    private static bool NeedsPermission(Activity activity) => OperatingSystem.IsAndroidVersionAtLeast(33) &&
        activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != global::Android.Content.PM.Permission.Granted;
    private static void Request(Activity activity) => activity.RequestPermissions([global::Android.Manifest.Permission.PostNotifications], NotificationRequest);

    internal static void FixNotifications(Activity activity)
    {
        if (NeedsPermission(activity) && (!File.Exists(Marker(activity)) || File.ReadAllText(Marker(activity)) != Denied ||
            activity.ShouldShowRequestPermissionRationale(global::Android.Manifest.Permission.PostNotifications))) Request(activity);
        else if (((NotificationManager)activity.GetSystemService(Context.NotificationService)).AreNotificationsEnabled())
            activity.StartActivity(new Intent(Settings.ActionChannelNotificationSettings).PutExtra(Settings.ExtraAppPackage,activity.PackageName)
                .PutExtra(Settings.ExtraChannelId,SyncService.Channel));
        else OpenNotifications(activity);
    }

    internal static void PermissionResult(Activity activity, int code, global::Android.Content.PM.Permission[] grants, bool guidance)
    {
        if (code != NotificationRequest || grants.Length == 0) return;
        if (Answer(activity, grants[0] == global::Android.Content.PM.Permission.Granted ? "" : Denied) && guidance) ShowGuidance(activity);
    }

    /// <summary>Opens the system's per-app notification controls, including after a denial.</summary>
    internal static void OpenNotifications(Activity activity) => activity.StartActivity(
        new Intent(Settings.ActionAppNotificationSettings).PutExtra(Settings.ExtraAppPackage, activity.PackageName));

    internal static void ShowGuidance(Activity activity, Func<bool> answered = null)
    {
        string guidance = activity.GetString(Resource.String.battery_guidance);
        if (ManualLaunch) guidance = string.Format(activity.GetString(Resource.String.guidance_paragraphs), guidance, activity.GetString(Resource.String.manual_launch_steps));
        Screens.DetailSheet.Confirmation(activity).SetTitle(Resource.String.background_sync).SetMessage(guidance)
            .SetPositiveButton(Resource.String.open_app_settings, (_, _) => { if (answered?.Invoke() == false) return; activity.StartActivity(new Intent(Settings.ActionApplicationDetailsSettings,
                global::Android.Net.Uri.FromParts("package", activity.PackageName, null))); })
            .SetNegativeButton(Resource.String.close, (_, _) => answered?.Invoke()).Show();
    }

    internal static bool ManualLaunch => IsManualBrand(Build.Manufacturer) || IsManualBrand(Build.Brand);
    private static bool IsManualBrand(string brand) => string.Equals(brand, "HONOR", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(brand, "HUAWEI", StringComparison.OrdinalIgnoreCase);
}
