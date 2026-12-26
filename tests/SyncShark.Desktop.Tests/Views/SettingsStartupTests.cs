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
            Assert.Equal(ClientText.Get(ClientKey.StartupEntryInUse), error.Text);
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
