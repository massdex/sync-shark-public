using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;
using Microsoft.Win32;
using ThemeMode = Massdex.SyncShark.Desktop.Services.ThemeMode;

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
        var host = new Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost([]);
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host, dialogs: dialogs);
        settings.BinAction.Execute(null);
        Assert.Equal(1, host.Sends); Assert.Empty(dialogs.Confirmations); Assert.NotNull(settings.BinSize);
        settings.BinAction.Execute("empty");
        Assert.True(Assert.Single(dialogs.Confirmations).IsDestructive); Assert.Equal(2, host.Sends);
        dialogs.ConfirmResult = true; settings.BinAction.Execute("empty");
        Assert.Equal(5, host.Sends); Assert.Null(settings.ErrorMessage);
        directory.Delete(true);
    });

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
            Assert.Equal(DesktopText.Get("StartupEntryInUse"), error.Text);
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
            var parent = Path.Combine(directory.FullName, "blocked");
            File.WriteAllText(parent, "");
            using var themes = new ThemeService(app, Path.Combine(parent, "theme.txt"));
            var settings = new SettingsViewModel(themes, new RecordingExternalActions());
            settings.Choice.Value = ThemeMode.Dark;
            Assert.True(settings.Choice.HasError);
            Assert.False(settings.IconStyle.HasError);
            settings.IconStyle.Value = StatusIconStyle.Symbol;
            Assert.True(settings.IconStyle.HasError);
            Assert.Null(settings.ErrorMessage);
            File.Delete(parent);
            settings.Choice.Value = ThemeMode.Dark;
            Assert.False(settings.Choice.HasError);
            Assert.True(settings.IconStyle.HasError);
        }
        finally { directory.Delete(true); app.Resources.MergedDictionaries[0] = palette; }
    });
}
