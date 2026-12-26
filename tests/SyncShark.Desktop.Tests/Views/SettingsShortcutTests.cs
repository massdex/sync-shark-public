using System.Reflection;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class SettingsShortcutTests(WpfTestApp wpf)
{
    [Fact]
    public void Settings_uses_the_tray_command_and_links_to_Windows_without_uninstalling() => wpf.Run(app =>
    {
        var host = TestHost.CreateHost(); var external = new RecordingExternalActions();
        using var themes = new ThemeService(app, System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString(), "theme.txt"));
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), external, host.Commands, themes);
        var settings = shell.Settings!; var view = new SettingsView { DataContext = settings };
        var window = new Window { DataContext = shell, Content = view, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show(); window.UpdateLayout();
            Assert.Equal(new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark, ThemeMode.Amoled, ThemeMode.HighContrast }, settings.Choices.Keys);
            var theme = XamlSmokeTests.FindVisualChildren<System.Windows.Controls.ComboBox>(view).Single(b => ReferenceEquals(b.ItemsSource, settings.Choices));
            Assert.Equal(settings.Choice.Value, theme.SelectedValue);
            Assert.Equal(["System", "Light", "Dark", "AMOLED", "High contrast"], theme.Items.Cast<KeyValuePair<ThemeMode, string>>().Select(c => c.Value));
            Assert.Equal(TrayState.Watching,view.FinPreview.Content);
            Assert.Same(view.FindResource("StatusMark"),view.FinPreview.ContentTemplate);
            Assert.Same(shell.Tray.PauseResumeCommand, view.PauseResume.Command);
            Assert.Same(settings.OpenInstalledApps, view.InstalledApps.Command);
            Assert.Equal("ms-settings:appsfeatures", view.InstalledApps.CommandParameter);
            view.InstalledApps.Command.Execute(view.InstalledApps.CommandParameter);
            Assert.Equal(view.InstalledApps.CommandParameter, Assert.Single(external.OpenedLinks));
            Assert.Equal(typeof(SettingsView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, settings.Version);
        } finally { window.Close(); }
    });
}
