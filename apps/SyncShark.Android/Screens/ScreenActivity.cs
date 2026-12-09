using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;

namespace SyncShark.Android.Screens;

/// <summary>Hosts a native destination with one inset-aware bar, content area and request lifetime.</summary>
public abstract class ScreenActivity : Activity
{
    private readonly CancellationTokenSource lifetime = new();
    private FrameLayout body;
    private TextView message;
    internal ScreenHost Host { get; private set; }
    internal CancellationToken Token => lifetime.Token;
    internal LinearLayout Page { get; private set; }

    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
        SetContentView(Resource.Layout.screen_shell);
        FindViewById(Resource.Id.screen_shell).SetFitsSystemWindows(true);
        SetActionBar(FindViewById<Toolbar>(Resource.Id.screen_bar));
        ActionBar.SetDisplayHomeAsUpEnabled(this is not Main);
        body = FindViewById<FrameLayout>(Resource.Id.screen_body);
        message = FindViewById<TextView>(Resource.Id.screen_message);
        Host = new ScreenHost(Token);
        // Android can restore a secondary activity first after a process restart.
        SyncService.Open(this);
    }

    protected override void OnDestroy()
    {
        Page = null;
        lifetime.Cancel();
        lifetime.Dispose();
        base.OnDestroy();
    }

    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId != global::Android.Resource.Id.Home) return base.OnOptionsItemSelected(item);
        Finish();
        return true;
    }

    internal void StartPage(string title, bool scrollable = true)
    {
        Title = title;
        Message(null);
        body.RemoveAllViews();
        Page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        if (!scrollable) { body.AddView(Page); return; }
        var scroll = new ScrollView(this);
        scroll.AddView(Page);
        body.AddView(scroll);
    }

    internal TextView Label(string text, LinearLayout form = null)
    {
        var label = new TextView(this) { Text = text };
        (form ?? Page).AddView(label);
        return label;
    }

    internal Button Button(string text, Action tap)
    {
        var button = new Button(this) { Text = text };
        button.Click += (_, _) => tap();
        Page.AddView(button);
        return button;
    }

    internal void Message(string text)
    {
        message.Text = text;
        message.Visibility = string.IsNullOrEmpty(text) ? ViewStates.Gone : ViewStates.Visible;
    }

    internal async void Run(Func<Task> work, CancellationToken scope = default)
    {
        try { await work(); }
        catch (System.OperationCanceledException) when (lifetime.IsCancellationRequested || scope.IsCancellationRequested) { }
        catch (Exception e) when (e is WarningException or JsonException or InvalidOperationException or IOException or UnauthorizedAccessException) {
            if (IsDestroyed || IsFinishing || scope.IsCancellationRequested) return;
            Message(e switch {
                WarningException => e.Message,
                JsonException => GetString(Resource.String.unreadable_sync_response),
                IOException or UnauthorizedAccessException => GetString(Resource.String.storage_operation_failed),
                _ => GetString(Resource.String.request_not_completed)
            });
        }
    }
}
