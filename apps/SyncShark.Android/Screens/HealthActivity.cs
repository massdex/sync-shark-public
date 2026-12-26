using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
using SystemSettings = Android.Provider.Settings;

namespace SyncShark.Android.Screens;

/// <summary>Displays local health observations and routes each action to the owner of that setting.</summary>
[Activity(Theme = "@style/ShellTheme", Exported = false)]
public sealed class HealthActivity : ScreenActivity
{
    private List<HealthChecks.Row>? displayed;
    private (View Card, StableRows<(HealthChecks.Check, string?), HealthChecks.Row> Rows)[]? groups;

    internal static void Open(Main ui)
    {
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(HealthActivity));
        ui.StartActivityForResult(new Intent(ui, typeof(HealthActivity)), Main.EditRequest);
    }

    /// <summary>Builds the health screen.</summary>
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Navigation.Visibility = ViewStates.Gone;
        Back.Enabled = true;
    }

    /// <summary>Starts listening for account changes.</summary>
    protected override void OnStart()
    {
        base.OnStart();
        HealthChecks.AccountChanged += Show;
    }

    /// <summary>Stops listening for account changes.</summary>
    protected override void OnStop()
    {
        HealthChecks.AccountChanged -= Show;
        base.OnStop();
    }

    /// <summary>Refreshes the shown checks.</summary>
    protected override void OnResume()
    {
        base.OnResume();
        Show();
    }

    internal override void PairsChanged()
    {
        base.PairsChanged();
        Show();
    }

    internal override void LeaveTask() => Finish();
    internal override bool SelectPeer(int id) => false;
    private void Show() => Display(HealthChecks.Read(this));

    internal void Display(List<HealthChecks.Row> checks)
    {
        if (displayed != null && displayed.SequenceEqual(checks)) return;
        displayed = checks;
        var cards = groups ??= BuildPage();
        // The pairs stand by name; the sort leaves the other checks, which have none, in their order above them.
        var shown = checks.OrderBy(c => c.PairName, StringComparer.CurrentCultureIgnoreCase).ToLookup(c => c.Level == Resource.String.health_ok);
        var (open, fine) = HealthChecks.Summary(this, checks);
        var keep = KeepPosition();
        Fill(0, open, shown[false]);
        Fill(1, fine, shown[true]);
        keep?.Invoke();

        void Fill(int group, string title, IEnumerable<HealthChecks.Row> rows)
        {
            var (card, list) = cards[group];
            HealthChecks.Row[] found = [.. rows];
            card.FindViewById<TextView>(Resource.Id.card_title)!.Text = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(title);
            card.Visibility = found.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
            list.Update(found);
        }
    }

    // A check can come, go or change its card above the one being read; that one then stays where it is on the screen. The top stays the top.
    private Action? KeepPosition()
    {
        var scroll = (ScrollView)Page.Parent!;
        int Top(View view)
        {
            using var place = new Rect();
            scroll.OffsetDescendantRectToMyCoords(view, place);
            return place.Top;
        }
        if (scroll.ScrollY == 0) return null;
        var read = groups!.Select(group => group.Card.FindViewById<LinearLayout>(Resource.Id.card_body)!)
            .SelectMany(body => Enumerable.Range(0, body.ChildCount).Select(i => body.GetChildAt(i)!)).FirstOrDefault(row => row.IsShown && Top(row) + row.Height > scroll.ScrollY);
        if (read == null) return null;
        var inset = Top(read) - scroll.ScrollY;
        return () =>
        {
            if (Page.IsLayoutRequested) AndroidX.Core.View.OneShotPreDrawListener.Add(Page, new Java.Lang.Runnable(() =>
            {
                if (read.IsAttachedToWindow) scroll.ScrollTo(0, Top(read) - inset);
            }));
        };
    }

    private (View, StableRows<(HealthChecks.Check, string?), HealthChecks.Row>)[] BuildPage()
    {
        StartPage(GetString(Resource.String.health_title));
        int gap = Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        Page.SetPadding(gap, gap, gap, gap);
        var built = Enumerable.Range(0, 2).Select(_ =>
        {
            var card = SettingsCard.Card(this, null);
            var body = card.FindViewById<LinearLayout>(Resource.Id.card_body)!;
            return (card, new StableRows<(HealthChecks.Check, string?), HealthChecks.Row>(body, c => (c.Kind, c.PairId),
                check => CreateRow(body, cancel => Fix(check.Kind, check.PairId, cancel)), BindRow));
        }).ToArray();
        var actions = new LinearLayout(this);
        Add(Resource.String.health_repair, () => Repair(null));
        Add(Resource.String.health_copy, () =>
        {
            var clipboard = (ClipboardManager)GetSystemService(ClipboardService)!;
            clipboard.PrimaryClip = ClipData.NewPlainText(GetString(Resource.String.health_title), HealthChecks.Report(this, displayed!));
            LogFiles.Result(nameof(ClientKey.Copy), ApiResult.Ok);
        });
        Page.AddView(actions, ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        return built;

        void Add(int label, Action act)
        {
            var button = DetailSheet.Styled(this, GetString(label), Resource.Attribute.materialButtonStyle);
            button.Click += (_, _) => act();
            DetailSheet.Beside(actions, button);
        }
    }

    /// <summary>A check with its button; <paramref name="fix"/> hears whether the button stood for Cancel.</summary>
    internal static View CreateRow(ViewGroup parent, Action<bool> fix)
    {
        var row = ListRow.Create(parent);
        row.SetPadding(0, 0, 0, 0); // The card or sheet has the distance to its edge.
        row.FindViewById<TextView>(Resource.Id.row_detail)!.SetMaxLines(int.MaxValue);
        var button = DetailSheet.Styled(parent.Context!, string.Empty, Resource.Attribute.materialButtonStyle);
        button.Click += (_, _) => fix(button.Selected);
        ListRow.Trailing(row).AddView(button);
        return row;
    }

    /// <summary>Shows what was checked, what was found, and the button where there is something to do.</summary>
    internal static void BindRow(View row, HealthChecks.Row check)
    {
        var ui = row.Context!;
        var fine = check.Level == Resource.String.health_ok;
        ListRow.Bind(row, ActivityIcon.Sign(ui, fine ? GlyphPaths.For(TrayState.Watching) : GlyphPaths.Attention), check.Subject(ui), check.Finding(ui));
        // The level is only a colour on the screen, so it is spoken first.
        row.ContentDescription = string.Join(ui.GetString(Resource.String.row_separator), ui.GetString(check.Level), row.ContentDescription);
        var sign = row.FindViewById<ImageView>(Resource.Id.row_icon)!;
        sign.ImageTintList = global::Android.Content.Res.ColorStateList.ValueOf(fine ? new Color(ui.GetColor(Resource.Color.shell_tick))
            : check.Level == Resource.String.health_warning ? new Color(ui.GetColor(Resource.Color.mark_working)) : Role(sign, Resource.Attribute.colorError));
        var fix = (Button)ListRow.Trailing(row).GetChildAt(0)!;
        fix.Selected = check.CanCancel;
        fix.Text = check.CanCancel ? ClientText.Get(ClientKey.Cancel)
            : ui.GetString(check.Kind == HealthChecks.Check.ManualLaunch ? Resource.String.open_app_settings : Resource.String.health_fix);
        fix.Enabled = check.CanCancel || check.CanStart;
        ListRow.Trailing(row).Visibility = check.CanFix ? ViewStates.Visible : ViewStates.Gone;
    }

    /// <summary>Outside the Health Check the line below the subject shows the level by its own colour.</summary>
    internal static void Mark(View row, int level)
    {
        var line = row.FindViewById<TextView>(Resource.Id.row_detail)!;
        line.SetTextColor(Role(line, level == Resource.String.health_problem ? Resource.Attribute.colorError
            : level == Resource.String.health_warning ? Resource.Attribute.colorOnSurface : Resource.Attribute.colorOnSurfaceVariant));
    }

    private static Color Role(View view, int attribute) => new(MaterialColors.GetColor(view, attribute));

    private void Fix(HealthChecks.Check action, string? pairId, bool cancel)
    {
        switch (action)
        {
            case HealthChecks.Check.Notifications or HealthChecks.Check.Battery or HealthChecks.Check.ManualLaunch: BatterySetup.Fix(this, action); break;
            case HealthChecks.Check.Pairs when cancel: Run(() => CancelRepair(pairId!)); break;
            case HealthChecks.Check.Pairs: Repair(pairId); break;
            case HealthChecks.Check.Account:
                SetResult(Result.Ok, new Intent().PutExtra(Main.PeerResult, Resource.Id.tab_settings));
                Finish();
                break;
            case HealthChecks.Check.Network: FolderAccess.OpenSettings(this, new Intent(SystemSettings.ActionWifiSettings)); break;
            case HealthChecks.Check.Storage: FolderAccess.OpenSettings(this); break;
        }
    }

    private async System.Threading.Tasks.Task CancelRepair(string pairId)
    {
        var result = await Host.Repair(pairId, true);
        if (!result.IsOk()) Message(ScreenHost.Failure(result));
    }

    /// <summary>Re-runs the checks after a permission answer.</summary>
    public override void OnRequestPermissionsResult(int code, string[] permissions, global::Android.Content.PM.Permission[] grants)
    {
        base.OnRequestPermissionsResult(code, permissions, grants);
        BatterySetup.PermissionResult(this, code, grants, false);
        Show();
    }

    private void Repair(string? pairId) => Run(async () =>
    {
        (string Id, string Name)[] eligible = pairId != null ? [(pairId, Pairs.FirstOrDefault(p => p.Definition.Id == pairId)?.Definition.Name ?? pairId)]
            : (await Host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList), after => new PageFrom(after, DefinitionOnly: true)))
                .Where(p => !p.Definition.Rules.Paused).Select(p => (p.Definition.Id, p.Definition.Name)).ToArray();
        if (eligible.Length == 0)
        {
            LogFiles.Result(nameof(CommandKeys.Repair), ApiResult.Refused);
            Message(GetString(Resource.String.health_no_repair));
            return;
        }
        var done = 0;
        var failures = new List<string>();
        if (pairId == null) LogFiles.Start(nameof(CommandKeys.Repair));
        try
        {
            foreach (var pair in eligible)
            {
                var result = await Host.Repair(pair.Id, false);
                if (result.IsOk()) done++;
                else failures.Add(string.Format(GetString(Resource.String.pair_action), pair.Name, ScreenHost.Failure(result)));
            }
        }
        finally
        {
            if (pairId == null) LogFiles.Summary(nameof(CommandKeys.Repair), done, failures.Count, done + failures.Count < eligible.Length ? LogLine.Stopped : null);
        }
        var summary = string.Format(GetString(Resource.String.health_repair_result), done, eligible.Length);
        if (!IsDestroyed && !IsFinishing) Message(string.Join(System.Environment.NewLine, failures.Prepend(summary)));
    });
}
