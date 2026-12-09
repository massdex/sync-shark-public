using System;
using global::Android.Content.PM;
using SyncShark.Android.Storage;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using global::Android.App;
using global::Android.OS;
using global::Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Owns native navigation and shows the pairs and their actions.</summary>
[global::Android.App.Activity(MainLauncher = true, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class Main : global::Android.App.Activity
{
    internal LinearLayout Page { get; private set; }
    private TextView battery;

    private readonly CancellationTokenSource lifetime = new();
    internal ScreenHost Host { get; private set; }
    internal CancellationToken Token => lifetime.Token;
    /// <summary>Application composition supplies the same bin used by the file writer.</summary>
    public static PrivateBin Bin { internal get; set; }

    protected override void OnDestroy()
    {
        lifetime.Cancel();
        base.OnDestroy();
    }

    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
        Host = new ScreenHost(Token);
        SyncService.Open(this);
        Home();
        BatterySetup.ShowFirstRun(this);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (battery != null) battery.Visibility = BatterySetup.ShouldWarn(this)
            ? global::Android.Views.ViewStates.Visible : global::Android.Views.ViewStates.Gone;
    }

    internal void StartPage(string title, bool home = false)
    {
        Title = title;
        battery = null;
        Page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var scroll = new ScrollView(this);
        scroll.SetFitsSystemWindows(true);
        scroll.AddView(Page);
        SetContentView(scroll);
        if (!home) Button(GetString(Resource.String.main), Home);
    }

    internal TextView Label(string text)
    {
        var label = new TextView(this) { Text = text };
        Page.AddView(label);
        return label;
    }

    internal Button Button(string text, Action tap)
    {
        var button = new Button(this) { Text = text };
        button.Click += (_, _) => tap();
        Page.AddView(button);
        return button;
    }

    internal async void Run(Func<Task> work)
    {
        try { await work(); }
        catch (System.OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (JsonException) { if (!IsDestroyed) Toast.MakeText(this, GetString(Resource.String.unreadable_sync_response), ToastLength.Long).Show(); }
        catch (System.ComponentModel.WarningException e) { if (!IsDestroyed) Toast.MakeText(this, e.Message, ToastLength.Long).Show(); }
        catch (InvalidOperationException) { if (!IsDestroyed) Toast.MakeText(this, Resource.String.request_not_completed, ToastLength.Long).Show(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            if (!IsDestroyed) Toast.MakeText(this, GetString(Resource.String.storage_operation_failed), ToastLength.Long).Show();
        }
    }

    internal void Home()
    {
        StartPage(GetString(Resource.String.app_name), home: true);
        var home = Page;
        var notices = Button(GetString(Resource.String.notice_bell), () => Run(new Notices(this).Show));
        notices.ContentDescription = GetString(Resource.String.notices);
        notices.Visibility = global::Android.Views.ViewStates.Gone;
        battery = Label(BatterySetup.Warning(this));
        if (!BatterySetup.ShouldWarn(this)) battery.Visibility = global::Android.Views.ViewStates.Gone;
        Button(GetString(Resource.String.activity), () => Run(new ActivityScreen(this).Show));
        Button(GetString(Resource.String.add_pair), () => new Pair(this).ShowPair(null));
        Button(GetString(Resource.String.settings), new Settings(this).Show);
        Button(GetString(Resource.String.refresh), Home);
        Run(async () => {
            var pairs = await Host.Rows<PairInfo>("pair.list", after => new PageFrom(after));
            if (Page != home) return;
            foreach (var pair in pairs) {
                if (pair.Notices > 0) notices.Visibility = global::Android.Views.ViewStates.Visible;
                Label(string.Format(GetString(Resource.String.pair_status), pair.Definition.Name, pair.ProblemText ?? pair.Phase ?? GetString(Resource.String.stopped)));
                Button(GetString(Resource.String.folder_settings), () => new Pair(this).ShowPair(pair));
                Button(GetString(Resource.String.sync_now), () => Run(async () => { await Host.Call("pair.repair", new RepairPair(pair.Definition.Id)); if (Page == home) Home(); }));
                var paused = !pair.Definition.Rules.Paused;
                Button(paused ? GetString(Resource.String.pause) : GetString(Resource.String.resume), () => Run(async () => {
                    await Host.Call("pair.setPaused", new SetPaused(paused, pair.Definition.Id));
                    if (Page == home) Home();
                }));
            }
        });
    }
}
