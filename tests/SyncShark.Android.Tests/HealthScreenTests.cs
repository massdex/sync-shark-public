using Android.App;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using SystemSettings = Android.Provider.Settings;

namespace SyncShark.Android.Tests;

/// <summary>Exercises the painted Health rows, their viewport and their Fix controls.</summary>
internal static class HealthScreenTests
{
    internal sealed class Capture : Instrumentation.ActivityMonitor
    {
        internal Intent? Opened;
        internal Exception? Refusal;
        public override Instrumentation.ActivityResult OnStartActivity(Intent? intent)
        {
            Opened = intent;
            if (Refusal != null) throw Refusal;
            return new(global::Android.App.Result.Canceled, null);
        }
    }

    private static void Networks()
    {
        var offline = HealthChecks.Network(NetworkPolicy.Decision.Offline);
        Check.Require(offline is { Level: var level, Detail: var text, CanFix: true } && level == Resource.String.health_warning && text == Resource.String.waiting_for_network, "An offline phone is not OK");
        Check.Require(HealthChecks.Network(NetworkPolicy.Decision.WaitingForWifi).Detail == Resource.String.health_wifi_wait &&
            HealthChecks.Network(NetworkPolicy.Decision.Allowed).Level == Resource.String.health_ok, "Wi-Fi hold and allowed network");
    }

    // The numbers over the two cards, with the words for one and for several.
    private static void Numbers(Context context)
    {
        HealthChecks.Row Of(int level) => new(HealthChecks.Check.Storage, level, Resource.String.health_storage_ok);
        void Says(string open, string fine, params int[] levels)
        {
            var said = HealthChecks.Summary(context, levels.Select(Of).ToArray());
            Check.Require(said == (open, fine), "The numbers are " + said);
        }
        int problem = Resource.String.health_problem, warning = Resource.String.health_warning, ok = Resource.String.health_ok;
        Says("2 problems · 1 warning", "6 checks passed", problem, warning, problem, ok, ok, ok, ok, ok, ok);
        Says("1 problem · 2 warnings", "1 check passed", warning, problem, warning, ok);
        Says("All OK", "3 checks passed", ok, ok, ok);
    }

    // The page names the pair; the report that is copied and exported counts it.
    private static void Names(Context context)
    {
        var row = new HealthChecks.Row(HealthChecks.Check.Pairs, Resource.String.health_ok, Resource.String.health_running, PairNumber: 3, PairId: "id", PairName: "Pair A");
        Check.Require(row.Subject(context) == "Pair A" && row.Finding(context) == ClientText.Get(ClientKey.HomeWatching) + System.Environment.NewLine +
            string.Format(context.GetString(Resource.String.health_last_sync), context.GetString(Resource.String.health_no_sync)), "A pair has its name, its state and its last sync");
        var report = HealthChecks.Report(context, [row]);
        Check.Require(report.Contains(row.Text(context), StringComparison.Ordinal) && report.Contains("3", StringComparison.Ordinal) && !report.Contains("Pair A", StringComparison.Ordinal), "The report names a pair");
    }

    private static View Shown(HealthActivity health, HealthChecks.Row check)
    {
        var view = (View)UiWait.Tree(health.Page).OfType<TextView>().Single(v => v.Id == Resource.Id.row_title && v.Text == check.Subject(health));
        while (view.FindViewById(Resource.Id.row_trailing) == null) view = (View)view.Parent!;
        return view;
    }

    private static int Top(ScrollView scroll, View view)
    {
        using var place = new global::Android.Graphics.Rect();
        scroll.OffsetDescendantRectToMyCoords(view, place);
        return place.Top;
    }

    internal static async Task Run(Instrumentation runner, TestHost fixture)
    {
        Networks();
        Numbers(runner.TargetContext!);
        Names(runner.TargetContext!);
        using var intent = new Intent(runner.TargetContext!, typeof(HealthActivity)).AddFlags(ActivityFlags.NewTask)!;
        var health = UiWait.Start<HealthActivity>(runner, intent);
        try
        {
            await UiWait.Rendered(runner, health, () => health.Pairs.Count == 2 && !health.Page.IsLayoutRequested && health.Page.Height > 0);
            await Anchor(runner, health, fixture);
            runner.RunOnMainSync(() =>
            {
                var checks = HealthChecks.Read(health).Select(c => c.PairId != null ? c with { CanFix = true, Detail = Resource.String.health_stopped } :
                    c.Kind == HealthChecks.Check.Notifications ? c with { CanFix = true, Detail = Resource.String.health_notif_off } :
                    c.Kind == HealthChecks.Check.Network ? HealthChecks.Network(NetworkPolicy.Decision.Offline) : c).ToList();
                health.Display(checks);
                View Fix(HealthChecks.Row check) => ListRow.Trailing(Shown(health, check)).GetChildAt(0)!;
                var target = checks.Single(c => c.PairId == "second"); var fix = (Button)Fix(target);
                health.Display(checks.Select(c => c == target ? c with { CanCancel = true, CanStart = false } : c).ToList());
                Check.Require(fix.Enabled && fix.Text == ClientText.Get(ClientKey.Cancel), "A user Repair must offer Cancel");
                health.Display(checks.Select(c => c == target ? c with { CanCancel = false, CanStart = false } : c).ToList());
                Check.Require(!fix.Enabled && fix.Text == health.GetString(Resource.String.health_fix), "A protected Repair must disable Fix");
                health.Display(checks);
                bool Any(bool ok) => checks.Any(c => c.Level == Resource.String.health_ok == ok);
                var titles = UiWait.Tree(health.Page).OfType<TextView>().Where(v => v.Id == Resource.Id.card_title && v.IsShown).Select(v => v.Text);
                var (open, fine) = HealthChecks.Summary(health, checks);
                var expected = new[] { Any(false) ? open : null, Any(true) ? fine : null }.Where(title => title != null)
                    .Select(title => System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(title!));
                Check.Require(titles.SequenceEqual(expected), "What needs the user stands above what is fine");
                using var monitor = new Capture();
                runner.AddMonitor(monitor);
                try
                {
                    var opened = UpdateCheckTests.Results(nameof(FolderAccess.OpenSettings));
                    Check.Require(Fix(checks.Single(c => c.Kind == HealthChecks.Check.Notifications)).PerformClick(), nameof(HealthScreenTests));
                    Check.Require(monitor.Opened?.Action == SystemSettings.ActionChannelNotificationSettings &&
                        monitor.Opened.GetStringExtra(SystemSettings.ExtraAppPackage) == health.PackageName &&
                        monitor.Opened.GetStringExtra(SystemSettings.ExtraChannelId) == SyncService.Channel && opened().SequenceEqual([LogFiles.Requested + "|"]), nameof(SyncService.Channel));
                    opened = UpdateCheckTests.Results(nameof(FolderAccess.OpenSettings));
                    Check.Require(Fix(checks.Single(c => c.Kind == HealthChecks.Check.Network)).PerformClick() && monitor.Opened?.Action == SystemSettings.ActionWifiSettings &&
                        opened().SequenceEqual([LogFiles.Requested + "|"]), "Opening the Wi-Fi settings is logged once: " + string.Join(" / ", opened()));
                    Pages(health, monitor, () => Fix(checks.Single(c => c.Kind == HealthChecks.Check.Storage)).PerformClick());
                }
                finally { runner.RemoveMonitor(monitor); }
                var refusals = UpdateCheckTests.Results(nameof(FolderAccess.OpenSettings));
                FolderAccess.OpenSettings(health, new Intent("no.such.settings"));
                Check.Require(refusals() is [var line] && line.StartsWith(ApiResult.Refused + "|", StringComparison.Ordinal) &&
                    health.FindViewById<TextView>(Resource.Id.screen_message) is { IsShown: true } said && said.Text == health.GetString(Resource.String.request_not_completed), "A page that Android refuses is logged and said");
                Check.Require(Fix(checks.Single(c => c.PairId == "second")).PerformClick(), nameof(HealthActivity));
            });
            await UiWait.Rendered(runner, health, () => health.FindViewById<TextView>(Resource.Id.screen_message)?.Text == string.Format(health.GetString(Resource.String.health_repair_result), 1, 1));
            var copied = UpdateCheckTests.Results(nameof(ClientKey.Copy));
            var group = UpdateCheckTests.Results("Repair");
            runner.RunOnMainSync(() =>
            {
                View Action(int label) => UiWait.Tree(health.Page).OfType<Button>().Single(v => v.Text == health.GetString(label));
                Check.Require(Action(Resource.String.health_copy).PerformClick() && copied().SequenceEqual([ApiResult.Ok + "|"]), "The copied report is logged once");
                Check.Require(Action(Resource.String.health_repair).PerformClick(), nameof(Resource.String.health_repair));
            });
            await UiWait.Rendered(runner, health, () => group().Length == 2, "Repair of several pairs is logged at its start and its end");
            Check.Require(group()[0] == LogLine.InProgressOutcome + "|" && group()[1].StartsWith(LogLine.EndedOutcome + "|", StringComparison.Ordinal), string.Join(" / ", group()));
            runner.RunOnMainSync(() =>
            {
                var gone = new HealthChecks.Row(HealthChecks.Check.Pairs, Resource.String.health_problem, Resource.String.health_stopped, true, 1, null, "gone");
                health.Display([gone]);
                Check.Require(ListRow.Trailing(Shown(health, gone)).GetChildAt(0)!.PerformClick(), "Repair a pair that is gone");
            });
            var refused = string.Format(health.GetString(Resource.String.health_repair_result), 0, 1) + System.Environment.NewLine + "gone: ";
            await UiWait.Rendered(runner, health, () => health.FindViewById<TextView>(Resource.Id.screen_message)?.Text is { } shown &&
                shown.StartsWith(refused, StringComparison.Ordinal) && shown.Length > refused.Length, "A failed Repair names its pair and reason");
            Check.Require(group().Length == 2, "The Repair of one pair is no group");
        }
        finally { runner.RunOnMainSync(health.Finish); }
    }

    // Each page is one line in the log, whether Android opens it or refuses it, and a refusal is said on the screen.
    private static void Pages(HealthActivity health, Capture monitor, Action storage)
    {
        foreach (var (page, open) in new (string, Action)[] {
            (SystemSettings.ActionManageAppAllFilesAccessPermission, storage),
            (SystemSettings.ActionRequestIgnoreBatteryOptimizations, () => BatterySetup.Fix(health, HealthChecks.Check.Battery)),
            (SystemSettings.ActionApplicationDetailsSettings, () => BatterySetup.Fix(health, HealthChecks.Check.ManualLaunch)),
            (SystemSettings.ActionAppNotificationSettings, () => BatterySetup.OpenNotifications(health)) })
        foreach (var refusal in new Exception?[] { null, new ActivityNotFoundException(), new Java.Lang.SecurityException() })
        {
            var (lines, guidance) = (UpdateCheckTests.Results(nameof(FolderAccess.OpenSettings)), UpdateCheckTests.Results(nameof(BatterySetup.ShowGuidance)));
            health.Message(null);
            monitor.Refusal = refusal;
            try { open(); } finally { monitor.Refusal = null; }
            var said = health.FindViewById<TextView>(Resource.Id.screen_message)!;
            Check.Require(monitor.Opened?.Action == page && guidance().Length == 0 && lines() is [var line] &&
                line.StartsWith((refusal == null ? LogFiles.Requested : ApiResult.Refused) + "|", StringComparison.Ordinal) &&
                said.IsShown == (refusal != null) && (refusal == null || said.Text == health.GetString(Resource.String.request_not_completed)),
                $"{page}, {refusal?.GetType().Name}: {string.Join(" / ", lines())}, {said.Text}");
        }
    }

    private static async Task Anchor(Instrumentation runner, HealthActivity health, TestHost fixture)
    {
        ScrollView scroll = null!;
        View row = null!;
        TextView detail = null!;
        int inset = 0, oldTop = 0;
        var placed = new TaskCompletionSource();
        runner.RunOnMainSync(() =>
        {
            var checks = HealthChecks.Read(health);
            row = Shown(health, checks.Single(c => c.PairId == "second"));
            detail = row.FindViewById<TextView>(Resource.Id.row_detail)!;
            scroll = (ScrollView)health.Page.Parent!;
            var size = scroll.LayoutParameters!;
            size.Height = row.Height;
            scroll.LayoutParameters = size;
            FoundationTests.AfterLayout(scroll, placed);
        });
        await placed.Task.WaitAsync(Check.HangLimit);
        runner.RunOnMainSync(() =>
        {
            detail.FocusableInTouchMode = true;
            Check.Require(detail.RequestFocus(), nameof(View.RequestFocus));
            oldTop = Top(scroll, row);
            scroll.ScrollTo(0, oldTop);
            inset = oldTop - scroll.ScrollY;
            Check.Require(scroll.ScrollY > 0 && inset == 0, nameof(Anchor));
        });
        // The new pair stands above the target, by its name, and changes its place.
        await fixture.Add("before", "/Before");
        try
        {
            runner.RunOnMainSync(SyncService.Status.Refresh);
            await UiWait.Rendered(runner, health, () => health.Pairs.Count == 3 && Top(scroll, row) > oldTop && !health.Page.IsLayoutRequested &&
                detail.Text == HealthChecks.Read(health).Single(c => c.PairId == "second").Finding(health) && detail.HasFocus && Top(scroll, row) - scroll.ScrollY == inset, nameof(Anchor));
        }
        finally
        {
            await fixture.Store.Pairs.RemoveAsync("before", default);
            fixture.Accounts.Remove("before");
        }
    }
}
