using System;
using System.Collections.Generic;
using System.IO;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using Settings = Android.Provider.Settings;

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
            SyncShark.Cli.Shared.LogFiles.Result(nameof(Answer), SyncShark.Cli.Shared.Api.ApiResult.Failed, detail: SyncShark.Host.RunLog.FailureTag(e));
            Screens.DetailSheet.Confirmation(activity).SetTitle(Resource.String.background_setup).SetMessage(Resource.String.storage_operation_failed)
                .SetPositiveButton(Resource.String.close, (_, _) => { }).Show();
            return false;
        }
    }
    private static bool NeedsPermission(Activity activity) => OperatingSystem.IsAndroidVersionAtLeast(33) &&
        activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != global::Android.Content.PM.Permission.Granted;
    private static void Request(Activity activity)
    {
        activity.RequestPermissions([global::Android.Manifest.Permission.PostNotifications], NotificationRequest);
        LogFiles.Result(nameof(NotificationRequest), LogLine.Requested);
    }

    internal static void FixNotifications(Activity activity)
    {
        if (NeedsPermission(activity) && (!File.Exists(Marker(activity)) || File.ReadAllText(Marker(activity)) != Denied ||
            activity.ShouldShowRequestPermissionRationale(global::Android.Manifest.Permission.PostNotifications))) Request(activity);
        else if (((NotificationManager)activity.GetSystemService(Context.NotificationService)).AreNotificationsEnabled())
        {
            activity.StartActivity(new Intent(Settings.ActionChannelNotificationSettings).PutExtra(Settings.ExtraAppPackage,activity.PackageName)
                .PutExtra(Settings.ExtraChannelId,SyncService.Channel));
            LogFiles.Result(nameof(FixNotifications), LogLine.Requested);
        }
        else OpenNotifications(activity);
    }

    internal static void PermissionResult(Activity activity, int code, global::Android.Content.PM.Permission[] grants, bool guidance)
    {
        if (code != NotificationRequest) return;
        var granted = grants.Length > 0 && grants[0] == global::Android.Content.PM.Permission.Granted;
        if (grants.Length > 0 && Answer(activity, granted ? "" : Denied) && guidance) ShowGuidance(activity);
        LogFiles.Result(nameof(NotificationRequest), grants.Length == 0 ? LogLine.Stopped : granted ? ApiResult.Ok : ApiResult.Refused);
    }

    /// <summary>Opens the system's per-app notification controls, including after a denial.</summary>
    internal static void OpenNotifications(Activity activity)
    {
        activity.StartActivity(new Intent(Settings.ActionAppNotificationSettings).PutExtra(Settings.ExtraAppPackage, activity.PackageName));
        LogFiles.Result(nameof(OpenNotifications), LogLine.Requested);
    }

    /// <summary>The numbered steps with their present state. They are read again whenever the sheet is back in front, so a step that was just done says so.</summary>
    internal static void ShowGuidance(Activity activity, Func<bool> answered = null)
    {
        var sheet = DetailSheet.Create(activity, activity.GetString(Resource.String.background_setup), out var body, out _);
        var steps = new List<View>();
        foreach (var check in HealthChecks.Background(activity))
        {
            var kind = check.Kind;
            var step = HealthActivity.CreateRow(body, _ =>
            {
                if (answered?.Invoke() == false) return;
                // The answer to Android's question opens these steps again.
                if (kind == HealthChecks.Check.Notifications && NeedsPermission(activity)) sheet.Dismiss();
                Fix(activity, kind);
            });
            steps.Add(step);
            Number((LinearLayout)step, steps.Count);
            body.AddView(step);
        }
        Paint();
        body.ViewTreeObserver.WindowFocusChange += (_, e) => { if (e.HasFocus) Paint(); };
        sheet.FindViewById(Resource.Id.sheet_close).Click += (_, _) => answered?.Invoke();
        sheet.Show();

        void Paint()
        {
            var checks = HealthChecks.Background(activity);
            for (var i = 0; i < steps.Count; i++)
            {
                HealthActivity.BindRow(steps[i], checks[i]);
                HealthActivity.Mark(steps[i], checks[i].Level);
            }
        }
    }

    // The number stands in a circle in place of the sign.
    private static void Number(LinearLayout step, int number)
    {
        var sign = step.FindViewById(Resource.Id.row_icon);
        sign.Visibility = ViewStates.Gone;
        var size = sign.LayoutParameters.Width;
        var circle = new global::Android.Graphics.Drawables.GradientDrawable();
        circle.SetShape(global::Android.Graphics.Drawables.ShapeType.Oval);
        circle.SetColor(MaterialColors.GetColor(step, Resource.Attribute.colorSecondaryContainer));
        var text = new TextView(step.Context) { Text = number.ToString(), Gravity = GravityFlags.Center, Background = circle };
        text.SetTextAppearance(Resource.Style.RowText);
        text.SetTextColor(new global::Android.Graphics.Color(MaterialColors.GetColor(step, Resource.Attribute.colorOnSecondaryContainer)));
        text.SetMinWidth(size);
        text.SetMinHeight(size);
        step.AddView(text, 0, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            { MarginEnd = ((ViewGroup.MarginLayoutParams)sign.LayoutParameters).MarginEnd });
    }

    /// <summary>Opens what lets the user put one of these checks right.</summary>
    internal static void Fix(Activity activity, HealthChecks.Check check)
    {
        if (check == HealthChecks.Check.Notifications) FixNotifications(activity);
        else FolderAccess.OpenSettings(activity, check == HealthChecks.Check.Battery ? Settings.ActionRequestIgnoreBatteryOptimizations : Settings.ActionApplicationDetailsSettings);
        if (check == HealthChecks.Check.ManualLaunch) LogFiles.Result(nameof(ShowGuidance), LogLine.Requested);
    }

    /// <summary>Whether this is an HONOR phone, whose system can show running work in its pill.</summary>
    internal static readonly bool IsHonor = MatchesBrand(Build.Manufacturer, Build.Brand, "HONOR");
    // The brands whose phones start background apps only after a manual launch switch.
    internal static bool ManualLaunch => IsHonor || MatchesBrand(Build.Manufacturer, Build.Brand, "HUAWEI");
    internal static bool MatchesBrand(string manufacturer, string brand, string expected) =>
        string.Equals(manufacturer, expected, StringComparison.OrdinalIgnoreCase) || string.Equals(brand, expected, StringComparison.OrdinalIgnoreCase);
}
