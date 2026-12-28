using System;
using System.Threading;
using System.Threading.Tasks;
using AndroidX.AppCompat.App;
using Google.Android.Material.AppBar;
using Google.Android.Material.BottomNavigation;
using Google.Android.Material.Snackbar;
using SyncShark.Host.Presentation;
using SyncShark.Cli.Shared;
using System.Collections.Generic;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;

namespace SyncShark.Android.Screens;

/// <summary>Hosts a native destination with one inset-aware bar, content area and request lifetime.</summary>
public abstract class ScreenActivity : AppCompatActivity
{
    private readonly CancellationTokenSource lifetime = new();
    // Android makes the activity and calls OnCreate before anything else, so what is always there from then on is set there.
    private FrameLayout body = null!;
    private TextView message = null!;
    internal ScreenHost Host { get; private set; } = null!;
    internal CancellationToken Token => lifetime.Token;
    /// <summary>The page in front. After OnDestroy there is none, so that nothing still takes an old page for the present one.</summary>
    internal LinearLayout Page { get; private set; } = null!;

    internal Appearance Appearance { get; private set; } = null!;
    internal (IReadOnlyList<PairInfo>? Items, string? Instance, long? Generation, TrayState State, bool Failed) Snapshot { get; private set; }
        = (null, null, null, TrayState.Starting, false);
    internal Notices? CurrentNotices;
    internal IReadOnlyList<PairInfo> Pairs => Snapshot.Items ?? [];
    internal BottomNavigationView Navigation { get; private set; } = null!;
    internal TaskBack Back { get; private set; } = null!;
    private View? bell;
    internal abstract bool SelectPeer(int id);
    internal abstract void LeaveTask();

    /// <summary>Builds the frame that every screen shares and makes sure that the sync service runs.</summary>
    protected override void OnCreate(Bundle? state)
    {
        Appearance = new Appearance(this);
        Appearance.Apply(this);
        base.OnCreate(state);
        Window!.SetDecorFitsSystemWindows(false);
        Window.SetStatusBarColor(global::Android.Graphics.Color.Transparent);
        Window.SetNavigationBarColor(global::Android.Graphics.Color.Transparent);
        var bars = AndroidX.Core.View.WindowCompat.GetInsetsController(Window, Window.DecorView)!;
        var light = (Resources!.Configuration!.UiMode & global::Android.Content.Res.UiMode.NightMask) != global::Android.Content.Res.UiMode.NightYes;
        bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = light;
        SetContentView(Resource.Layout.screen_shell);
        FindViewById(Resource.Id.screen_shell)!.SetOnApplyWindowInsetsListener(new ShellInsets());
        var bar = FindViewById<MaterialToolbar>(Resource.Id.screen_bar)!;
        // The bar makes its title and the line below it when they first have words, for one line each. Here each takes a second line for long words, and no more, so that the page keeps its room.
        bar.ChildViewAdded += (_, e) => { if (e.Child is TextView words) { words.SetSingleLine(false); words.SetMaxLines(2); } };
        SetSupportActionBar(bar);
        SupportActionBar!.SetDisplayHomeAsUpEnabled(this is not Main);
        Navigation = FindViewById<BottomNavigationView>(Resource.Id.peer_navigation)!;
        // Home and Settings have signs that no other platform draws, so theirs stand in the menu file.
        foreach (var (tab, sign) in new[] { (Resource.Id.tab_pairs, GlyphPaths.Link), (Resource.Id.tab_files, GlyphPaths.For(FileGroup.Folders)), (Resource.Id.tab_activity, GlyphPaths.Activity) })
            Navigation.Menu.FindItem(tab)!.SetIcon(ActivityIcon.Sign(this, sign));
        FindViewById<ImageButton>(Resource.Id.add_pair_fab)!.SetImageDrawable(ActivityIcon.Sign(this, GlyphPaths.Add));
        foreach (var (tab, title) in new[] { (Resource.Id.tab_home, ClientKey.HomePage), (Resource.Id.tab_pairs, ClientKey.Pairs), (Resource.Id.tab_files, ClientKey.FilesTab),
            (Resource.Id.tab_activity, ClientKey.ActivityTab), (Resource.Id.tab_settings, ClientKey.SettingsPage) })
            Navigation.Menu.FindItem(tab)!.SetTitle(ClientText.Get(title));
        Navigation.ItemSelected += (_, e) => e.Handled = SelectPeer(e.Item.ItemId);
        Navigation.ItemReselected += (_, e) => SelectPeer(e.Item.ItemId);
        Back = new TaskBack(LeaveTask);
        OnBackPressedDispatcher.AddCallback(this, Back);
        body = FindViewById<FrameLayout>(Resource.Id.screen_body)!;
        message = FindViewById<TextView>(Resource.Id.screen_message)!;
        Host = new ScreenHost(Token);
        // Android can restore a secondary activity first after a process restart.
        SyncService.Open(this);
    }

    protected override void OnStart() { base.OnStart(); SyncService.Status.Changed += PairsChanged; SyncService.Status.Refresh(); }
    protected override void OnStop() { SyncService.Status.Changed -= PairsChanged; base.OnStop(); }

    /// <summary>Puts the bell for the notices into the bar.</summary>
    public override bool OnCreateOptionsMenu(IMenu? menu)
    {
        var item = menu!.Add(0, Resource.Id.notices_action, 0, ClientText.Get(ClientKey.Notices))!;
        item.SetShowAsAction(ShowAsAction.Always);
        item.SetActionView(Resource.Layout.notice_bell);
        bell = item.ActionView!;
        bell.Click += (_, _) => Run(new Notices(this).Show);
        PaintBell();
        base.OnCreateOptionsMenu(menu);
        return true;
    }

    private void PairsChanged(Exception? error)
    {
        var status = SyncService.Status;
        Snapshot = (status.Items, status.Items == null ? Snapshot.Instance : status.Instance,
            status.Generation, status.State, status.Failed);
        PairsChanged();
        if (error != null) Run(() => Task.FromException(error));
    }

    internal virtual void PairsChanged()
    {
        if (Snapshot.Items != null) Message(null, Resource.String.host_unavailable);
        PaintBell();
        if (Snapshot.Items != null) CurrentNotices?.PairsChanged();
    }
    private void PaintBell()
    {
        if (bell == null) return;
        var count = PairStateMapper.NoticeCount(Pairs);
        var badge = bell.FindViewById<TextView>(Resource.Id.notice_count)!;
        badge.Visibility = count > 0 ? ViewStates.Visible : ViewStates.Gone;
        badge.Text = count?.ToString();
        bell.FindViewById<ImageView>(Resource.Id.notice_sign)!.SetImageDrawable(count > 0 ? ActivityIcon.Sign(this, GlyphPaths.BellFilled, filled: true) : ActivityIcon.Sign(this, GlyphPaths.Bell));
        bell.TooltipText = ClientText.Get(ClientKey.Notices);
        bell.ContentDescription = count > 0 ? string.Format(GetString(Resource.String.notices_count), count) : ClientText.Get(ClientKey.Notices);
    }

    protected override void OnDestroy()
    {
        Page = null!;
        lifetime.Cancel();
        lifetime.Dispose();
        base.OnDestroy();
    }

    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId == Resource.Id.notices_action) { Run(new Notices(this).Show); return true; }
        if (item.ItemId != global::Android.Resource.Id.Home) return base.OnOptionsItemSelected(item);
        LeaveTask();
        return true;
    }

    internal void UseBody(FrameLayout destination)
    {
        ClearFrame();
        body = destination;
        var content = body.GetChildAt(Index.Start.Value);
        Page = ((content is ScrollView scroll ? scroll.GetChildAt(Index.Start.Value) : content) as LinearLayout)!; // A frame without a page yet gets one from StartPage.
    }

    /// <summary>The line below the title; null hides it. A page that comes to the front starts without one.</summary>
    internal string? Subtitle { get => SupportActionBar!.Subtitle; set => SupportActionBar!.Subtitle = value; }

    /// <summary>The bar above the bottom buttons; without buttons it goes. An entry without an action is a text beside them. A page that comes to the front starts without the bar.</summary>
    internal void Actions(params (string Label, Action? Act, bool Main, bool Enabled)[] buttons)
    {
        var row = FindViewById<LinearLayout>(Resource.Id.page_buttons)!;
        row.RemoveAllViews();
        FindViewById(Resource.Id.page_actions)!.Visibility = buttons.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        foreach (var (label, act, main, enabled) in buttons) {
            TextView part;
            if (act == null) { part = new TextView(this) { Text = label }; part.SetTextAppearance(Resource.Style.RowText); }
            else {
                part = DetailSheet.Styled(this, label, main ? Resource.Attribute.shellMainAction : Resource.Attribute.materialButtonStyle);
                part.Enabled = enabled;
                part.Click += (_, _) => act();
            }
            DetailSheet.Beside(row, part);
        }
    }
    private void ClearFrame()
    {
        Subtitle = null;
        Actions();
    }

    /// <summary>A message with one action, such as Undo, that goes by itself. <paramref name="over"/> is a view of the sheet it belongs to; without it the message stands above the bottom buttons.</summary>
    internal void Say(string text, string action, Action act, View? over = null)
    {
        var said = Snackbar.Make(over ?? body, text, BaseTransientBottomBar.LengthLong).SetAction(action, _ => act());
        if (over == null) said.SetAnchorView(Navigation);
        said.Show();
    }

    internal void StartPage(string title, bool scrollable = true)
    {
        Title = title;
        ClearFrame();
        Message(null);
        body.RemoveAllViews();
        Page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        if (!scrollable) { body.AddView(Page); return; }
        var scroll = new ScrollView(this);
        scroll.AddView(Page);
        body.AddView(scroll);
    }

    internal TextView Label(string text, LinearLayout? form = null)
    {
        var label = new TextView(this) { Text = text };
        (form ?? Page).AddView(label);
        return label;
    }

    internal Button Button(string text, Action tap)
    {
        var button = new Google.Android.Material.Button.MaterialButton(this) { Text = text };
        button.Click += (_, _) => tap();
        Page.AddView(button, ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        return button;
    }

    internal void Message(string? text, int? expectedResource = null)
    {
        if (expectedResource is int id && (message.Visibility != ViewStates.Visible || message.Text != GetString(id))) return;
        message.Text = text;
        message.Visibility = string.IsNullOrEmpty(text) ? ViewStates.Gone : ViewStates.Visible;
    }

    internal void TryAgain(Action attempt)
    {
        if (IsFinishing || IsDestroyed) return;
        var page = Page;
        DetailSheet.Confirmation(this).SetMessage(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed))
            .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { })
            .SetPositiveButton(ClientText.Get(ClientKey.TryAgain), (_, _) => {
                if (!IsFinishing && !IsDestroyed && Page == page) attempt();
            }).Show();
    }

    internal async void Run(Func<Task> work, CancellationToken scope = default)
    {
        try { await work(); }
        catch (System.OperationCanceledException) when (lifetime.IsCancellationRequested || scope.IsCancellationRequested) { }
        catch (global::SyncShark.Core.Contracts.ItemFailedException e) when (e.Cause == global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed) {
            if (!scope.IsCancellationRequested) Message(e.Message);
        }
        catch (Exception e) when (InlineFolderLoad.Expected(e)) {
            if (scope.IsCancellationRequested) return;
            var said = LogFiles.Report(GetType().Name, e);
            if (!IsDestroyed && !IsFinishing) Message(said);
        }
    }
}
