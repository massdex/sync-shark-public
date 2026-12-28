using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;
using Microsoft.Win32;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class SettingsStartupTests(WpfTestApp wpf)
{
    /// <summary>Only confirmation empties the bin, then Settings refreshes the size.</summary>
    [Fact]
    public void Bin_preview_and_cancellation_never_empty_and_confirmation_remeasures() => wpf.Run(app =>
    {
        var directory = Directory.CreateTempSubdirectory();
        using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
        var host = new PairsViewModelTests.RecordingHost(new([]));
        bool[] Previews() { var sent = host.Sent.Cast<EmptyBin>().Select(bin => bin.Preview).ToArray(); host.Sent.Clear(); return sent; }
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host, dialogs: dialogs);
        settings.Bin.Action.Execute(null);
        Assert.Equal([true], Previews()); Assert.Empty(dialogs.Confirmations); Assert.Matches(@"^\S+ \S*B now\.$", settings.Bin.Size);
        settings.Bin.Action.Execute("empty");
        Assert.True(Assert.Single(dialogs.Confirmations).IsDestructive); Assert.Equal([true], Previews());
        dialogs.ConfirmResult = true; settings.Bin.Action.Execute("empty");
        Assert.Equal([true, false, true], Previews()); Assert.Null(settings.Bin.ErrorMessage);
        directory.Delete(true);
    });

    /// <summary>See Size leaves one line; the measuring before the question of Empty leaves none.</summary>
    [Fact]
    public async Task A_press_that_measures_the_bin_leaves_one_line()
    {
        var bin = new RecoveryBin(new PairsViewModelTests.RecordingHost(new([])), new RecordingDialogService { ConfirmResult = false });
        await FailureLog.Presses(() => bin.Action.ExecuteAsync(), nameof(ClientKey.SeeBinSize));
        await FailureLog.Presses(() => bin.Action.ExecuteAsync("empty"));
    }

    /// <summary>When emptying and measuring both fail, the row says why emptying failed too.</summary>
    [Fact]
    public void A_failed_empty_keeps_its_reason_when_measuring_fails() => wpf.Run(app =>
    {
        var host = new FailingBin();
        var directory = Directory.CreateTempSubdirectory();
        using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host, dialogs: new RecordingDialogService());
        settings.Bin.Action.Execute("empty");
        Assert.Contains("Bin is in use", settings.Bin.ErrorMessage);
        Assert.Contains("Bin cannot be measured", settings.Bin.ErrorMessage);
        Assert.Equal([true, false, true], host.Previews);
        directory.Delete(true);
    });

    // Emptying fails, and so does every measurement after it.
    private sealed class FailingBin() : ForwardingHost(new([]))
    {
        internal List<bool> Previews { get; } = [];
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            var preview = Assert.IsType<EmptyBin>(input).Preview;
            Previews.Add(preview);
            return Task.FromResult<ApiResult>(!preview ? new(ApiResult.Failed, Reason: "Bin is in use")
                : Previews.Contains(false) ? new(ApiResult.Failed, Reason: "Bin cannot be measured") : new(ApiResult.Ok, 1L));
        }
    }

    [Fact]
    public void The_rename_setting_is_read_from_the_host_and_saved_by_it() => wpf.Run(app =>
    {
        var directory = Directory.CreateTempSubdirectory(); var palette = app.Resources.MergedDictionaries[0];
        using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
        var host = new Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost([]);
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host);
        HostInfo Info(bool fix) => new("host", ApiWire.Version, [], HostInfo.Ready, null, 0, new(fix));
        // The row shows the host's saved value from the status read.
        settings.ApplyStatus(new(new(ApiResult.Ok), Info(true), []));
        Assert.True(settings.FixWindowsNames.Value);
        // A change is sent to the host; while the host refuses it, the row keeps the host's value and shows why.
        host.StartupRefusal = "This service cannot take app settings.";
        settings.FixWindowsNames.Value = false;
        Assert.True(settings.FixWindowsNames.Value); Assert.True(settings.FixWindowsNames.HasError);
        host.StartupRefusal = null; var sends = host.Sends;
        settings.FixWindowsNames.Value = false;
        Assert.False(settings.FixWindowsNames.Value); Assert.False(settings.FixWindowsNames.HasError); Assert.Equal(sends + 1, host.Sends);
        Assert.False(File.Exists(Path.Combine(directory.FullName, "fix-windows-names.txt")));
        directory.Delete(true); app.Resources.MergedDictionaries[0] = palette;
    });

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Toggle_preserves_host_and_shows_a_collision_only_beside_the_switch(ThemeMode mode) => wpf.Run(app =>
    {
        var runKey = @"Software\" + Guid.NewGuid();
        using var key = Registry.CurrentUser.CreateSubKey(runKey);
        const string host = "\"C:/Product/app/syncshark.exe\" host start";
        const string desktop = "Sync Shark Desktop";
        key.SetValue("Sync Shark", host);
        var directory = Directory.CreateTempSubdirectory();
        var palette = app.Resources.MergedDictionaries[0];
        using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
        themes.Select(mode);
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), runKey);
        var view = new SettingsView { DataContext = settings };
        var window = new Window { Content = view, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            var toggle = view.StartupToggle;
            var click = (IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!;
            var row = Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(toggle.Parent);
            var error = (TextBlock)row.Template.FindName("ErrorText", row);
            Assert.True(row.IsAncestorOf(error));
            Assert.False(toggle.IsChecked);
            click.Toggle();
            Assert.Equal("\"" + Path.Combine(AppContext.BaseDirectory, desktop + ".exe") + "\" --tray", key.GetValue(desktop));
            Assert.Equal(host, key.GetValue("Sync Shark"));
            click.Toggle();
            Assert.Null(key.GetValue(desktop));
            key.SetValue(desktop, "other.exe");
            click.Toggle();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            Assert.False(toggle.IsChecked);
            Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.StartupEntryInUse), error.Text);
            Assert.True(error.IsVisible);
            Assert.Null(settings.ErrorMessage);
            var tabs = Assert.Single(((Grid)view.Content).Children.OfType<TabControl>());
            tabs.SelectedIndex = 1;
            window.UpdateLayout();
            Assert.False(error.IsVisible);
            tabs.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Equal("other.exe", key.GetValue(desktop));
            key.DeleteValue(desktop);
            click.Toggle();
            Assert.True(toggle.IsChecked);
            Assert.Equal(Visibility.Collapsed, error.Visibility);
            Assert.Equal(host, key.GetValue("Sync Shark"));
        }
        finally { window.Close(); Registry.CurrentUser.DeleteSubKey(runKey); directory.Delete(true); app.Resources.MergedDictionaries[0] = palette; }
    });

    private const string SyncEntry = "Sync Shark", TrayEntry = "Sync Shark Desktop";
    private const string SyncSwitch = "SyncStartupToggle", TraySwitch = "StartupToggle";

    /// <summary>The sync switch starts the host itself at sign-in, shows that it does, and takes its entry away again.</summary>
    [Fact]
    public void The_sync_switch_writes_shows_and_removes_its_entry() => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var sync = new Row(view, SyncSwitch);
        Assert.False(sync.IsOn);
        sync.Press();
        Assert.Equal(Program("Sync Shark.exe"), key.GetValue(SyncEntry)); Assert.True(sync.IsOn); Assert.Null(sync.Error);
        sync.Press();
        Assert.Null(key.GetValue(SyncEntry)); Assert.False(sync.IsOn); Assert.Null(sync.Error);
    });

    /// <summary>Turning one switch on or off changes nothing of the other.</summary>
    [Theory, InlineData(SyncSwitch, TraySwitch, TrayEntry), InlineData(TraySwitch, SyncSwitch, SyncEntry)]
    public void Each_switch_leaves_the_entry_of_the_other_alone(string pressed, string other, string otherEntry) => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var (own, kept) = (new Row(view, pressed), new Row(view, other));
        own.Press(); Assert.True(own.IsOn); Assert.Null(key.GetValue(otherEntry)); Assert.False(kept.IsOn);
        own.Press(); kept.Press();
        var command = Assert.IsType<string>(key.GetValue(otherEntry));
        own.Press(); Assert.True(own.IsOn); Assert.Equal(command, key.GetValue(otherEntry));
        own.Press(); Assert.False(own.IsOn); Assert.Equal(command, key.GetValue(otherEntry)); Assert.True(kept.IsOn);
    });

    /// <summary>The commands that older versions left start sync too: they count as on, become the command of today when turned on, and go when turned off.</summary>
    [Theory, InlineData("Sync Shark.exe", " --notify-ready"), InlineData("syncshark.exe", " host start")]
    public void An_older_sync_entry_counts_as_on_is_renewed_and_goes_when_turned_off(string program, string arguments) => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var older = Program(program) + arguments;
        var sync = new Row(view, SyncSwitch);
        // A refused press leaves the switch off, so the next one turns on over the older entry that has taken the place of the foreign one.
        key.SetValue(SyncEntry, "other.exe"); sync.Press(); Assert.NotNull(sync.Error);
        key.SetValue(SyncEntry, older); sync.Press();
        Assert.Equal(Program("Sync Shark.exe"), key.GetValue(SyncEntry)); Assert.True(sync.IsOn); Assert.Null(sync.Error);
        sync.Press();
        Assert.Null(key.GetValue(SyncEntry)); Assert.False(sync.IsOn);
    });

    /// <summary>An old tray entry without the tray argument opens the window at sign-in, so turning the switch on writes the command of today over it.</summary>
    [Fact]
    public void An_older_tray_entry_starts_in_the_tray_once_turned_on() => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var tray = new Row(view, TraySwitch);
        key.SetValue(TrayEntry, "other.exe"); tray.Press(); Assert.NotNull(tray.Error);
        key.SetValue(TrayEntry, Program("Sync Shark Desktop.exe")); tray.Press();
        Assert.Equal(Program("Sync Shark Desktop.exe") + " --tray", key.GetValue(TrayEntry)); Assert.True(tray.IsOn); Assert.Null(tray.Error);
        Assert.Null(key.GetValue(SyncEntry));
    });

    /// <summary>Another program's command under the name is kept, and only the switch it stopped says so.</summary>
    [Theory, InlineData(SyncSwitch, SyncEntry, ThemeMode.Light), InlineData(TraySwitch, TrayEntry, ThemeMode.Light),
        InlineData(SyncSwitch, SyncEntry, ThemeMode.Dark), InlineData(TraySwitch, TrayEntry, ThemeMode.Dark)]
    public void A_foreign_command_is_refused_beside_its_switch(string refused, string entry, ThemeMode mode) => WithStartup(mode, (key, view) =>
    {
        key.SetValue(entry, "other.exe");
        var row = new Row(view, refused);
        row.Press();
        FolderChangesRenderTests.PictureFile(view, "Startup-refused-" + refused, mode.ToString());
        Assert.False(row.IsOn); Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.StartupEntryInUse), row.Error);
        Assert.Equal("other.exe", key.GetValue(entry));
    });

    /// <summary>A switch that failed shows nothing beside the other, and the other's success does not clear it.</summary>
    [Theory, InlineData(SyncSwitch, SyncEntry, TraySwitch), InlineData(TraySwitch, TrayEntry, SyncSwitch)]
    public void The_failure_of_one_switch_shows_nothing_beside_the_other(string failing, string entry, string other) => WithStartup(ThemeMode.Light, (key, view) =>
    {
        key.SetValue(entry, "other.exe");
        var (failed, working) = (new Row(view, failing), new Row(view, other));
        failed.Press();
        Assert.NotNull(failed.Error); Assert.Null(working.Error);
        working.Press();
        Assert.True(working.IsOn); Assert.Null(working.Error); Assert.NotNull(failed.Error);
    });

    /// <summary>Both switches of the group lie inside the page, wide and at the narrowest the window allows beside its menu.</summary>
    [Theory, InlineData(ThemeMode.Light, false), InlineData(ThemeMode.Dark, false), InlineData(ThemeMode.Light, true), InlineData(ThemeMode.Dark, true)]
    public void The_start_with_Windows_group_fits_the_page(ThemeMode mode, bool narrow) => WithStartup(mode, (_, view) =>
    {
        if (narrow)
        {
            var window = Window.GetWindow(view);
            var page = (double)view.FindResource("ShellMinWidth") - ((GridLength)view.FindResource("ExpandedRailColumn")).Value;
            window.Width = page + window.ActualWidth - view.ActualWidth; window.UpdateLayout();
        }
        var tray = new Row(view, TraySwitch);
        tray.Press(); Assert.True(tray.IsOn);
        Assert.IsType<CheckBox>(view.FindName(TraySwitch)).BringIntoView(); view.UpdateLayout();
        FolderChangesRenderTests.PictureFile(view, "Startup-" + (narrow ? "narrow" : "wide"), mode.ToString());
        foreach (var name in new[] { SyncSwitch, TraySwitch })
        {
            var toggle = Assert.IsType<CheckBox>(view.FindName(name));
            var place = toggle.TransformToAncestor(view).TransformBounds(new Rect(toggle.RenderSize));
            Assert.InRange(place.Left, 0, view.ActualWidth); Assert.InRange(place.Right, 0, view.ActualWidth);
        }
    });

    private static string Program(string file) => "\"" + Path.Combine(AppContext.BaseDirectory, file) + "\"";

    // The General tab over a registry key of its own, never the one Windows reads.
    private void WithStartup(ThemeMode mode, Action<RegistryKey, SettingsView> check) => wpf.Run(app => XamlSmokeTests.WithThemes(app, mode, themes =>
    {
        var runKey = @"Software\" + Guid.NewGuid();
        using var key = Registry.CurrentUser.CreateSubKey(runKey);
        try
        {
            var page = new SettingsView { DataContext = new SettingsViewModel(themes, new RecordingExternalActions(), runKey) };
            ReviewRegressionTests.WithView(page, _ => check(key, page));
        }
        finally { Registry.CurrentUser.DeleteSubKey(runKey); }
    }));

    // One switch as the user sees it: its state, and the reason shown in its own row.
    private sealed class Row(SettingsView view, string name)
    {
        private readonly CheckBox toggle = Assert.IsType<CheckBox>(view.FindName(name));
        internal bool IsOn => toggle.IsChecked == true;
        internal string? Error
        {
            get
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind); view.UpdateLayout();
                var row = Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(toggle.Parent);
                var text = (TextBlock)row.Template.FindName("ErrorText", row);
                return text.IsVisible ? text.Text : null;
            }
        }
        internal void Press()
        {
            ((IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind); view.UpdateLayout();
        }
    }

    [Fact]
    public void Preference_failures_do_not_clear_or_replace_another_rows_error() => wpf.Run(app =>
    {
        var directory = Directory.CreateTempSubdirectory();
        var palette = app.Resources.MergedDictionaries[0];
        try
        {
            var host = new Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost([]) { StartupRefusal = "Save refused" };
            using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
            var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host);
            settings.Choice.Value = ThemeMode.Dark;
            Assert.True(settings.Choice.HasError);
            Assert.False(settings.IconStyle.HasError);
            settings.IconStyle.Value = StatusIconStyle.Symbol;
            Assert.True(settings.IconStyle.HasError);
            Assert.Null(settings.ErrorMessage);
            host.StartupRefusal = null;
            settings.Choice.Value = ThemeMode.Dark;
            Assert.False(settings.Choice.HasError);
            Assert.True(settings.IconStyle.HasError);
        }
        finally { directory.Delete(true); app.Resources.MergedDictionaries[0] = palette; }
    });
}
