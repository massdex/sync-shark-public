using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using global::Android.App;
using global::Android.OS;
using global::Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Owns native navigation and shows the pairs and their actions.</summary>
[Activity(Label = "Sync Shark", MainLauncher = true, Exported = true)]
public sealed partial class Main : global::Android.App.Activity
{
    private LinearLayout page;
    private TextView battery;

    private readonly CancellationTokenSource lifetime = new();
    private static readonly JsonSerializerOptions Reply = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() }
    };

    protected override void OnDestroy()
    {
        lifetime.Cancel();
        base.OnDestroy();
    }

    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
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

    private void StartPage(string title, bool home = false)
    {
        Title = title;
        battery = null;
        page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var scroll = new ScrollView(this);
        scroll.AddView(page);
        SetContentView(scroll);
        if (!home) Button("Main", Home);
    }

    private TextView Label(string text)
    {
        var label = new TextView(this) { Text = text };
        page.AddView(label);
        return label;
    }

    private Button Button(string text, Action tap)
    {
        var button = new Button(this) { Text = text };
        button.Click += (_, _) => tap();
        page.AddView(button);
        return button;
    }

    private async void Run(Func<Task> work)
    {
        try { await work(); }
        catch (System.OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (JsonException) { if (!IsDestroyed) Toast.MakeText(this, "Unreadable sync response", ToastLength.Long).Show(); }
        catch (InvalidOperationException e) { if (!IsDestroyed) Toast.MakeText(this, e.Message, ToastLength.Long).Show(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            if (!IsDestroyed) Toast.MakeText(this, "Storage operation failed", ToastLength.Long).Show();
        }
    }

    private async Task<object> Call<T>(string method, T input)
    {
        var api = SyncService.Api ?? throw new InvalidOperationException("Sync host unavailable. Refresh when a permitted network is connected.");
        var result = await api.Call(method, input, lifetime.Token);
        if (!result.IsOk()) throw new InvalidOperationException(result.Reason ?? result.Status);
        return result.Value;
    }

    private static T Value<T>(object value) where T : class => value as T ??
        (value is JsonElement json ? json.Deserialize<T>(Reply) : null) ?? throw new JsonException();

    private async Task<List<T>> Rows<T>(string method, Func<string, object> request)
    {
        var rows = new List<T>();
        string next = null;
        do {
            var result = Value<Page<T>>(await Call(method, request(next)));
            rows.AddRange(result.Items);
            next = result.Next;
        } while (next != null);
        return rows;
    }

    private void Home()
    {
        StartPage("Sync Shark", home: true);
        var home = page;
        var notices = Button("\U0001F514", () => Run(ShowNotices));
        notices.ContentDescription = "Notices";
        notices.Visibility = global::Android.Views.ViewStates.Gone;
        battery = Label(BatterySetup.Warning);
        if (!BatterySetup.ShouldWarn(this)) battery.Visibility = global::Android.Views.ViewStates.Gone;
        Button("Activity", () => Run(ShowActivity));
        Button("Add pair", () => ShowPair(null));
        Button("Settings", ShowSettings);
        Button("Refresh", Home);
        Run(async () => {
            var pairs = await Rows<PairInfo>("pair.list", after => new PageFrom(after));
            if (page != home) return;
            foreach (var pair in pairs) {
                if (pair.Notices > 0) notices.Visibility = global::Android.Views.ViewStates.Visible;
                Label($"{pair.Definition.Name} — {pair.ProblemText ?? pair.Phase ?? "Stopped"}");
                Button("Folder settings", () => ShowPair(pair));
                Button("Sync now", () => Run(async () => { await Call("pair.repair", new RepairPair(pair.Definition.Id)); if (page == home) Home(); }));
                var paused = !pair.Definition.Rules.Paused;
                Button(paused ? "Pause" : "Resume", () => Run(async () => {
                    await Call("pair.setPaused", new SetPaused(paused, pair.Definition.Id));
                    if (page == home) Home();
                }));
            }
        });
    }
}
