using System.Reflection;
using System.Windows;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class SettingsShortcutTests(WpfTestApp wpf)
{
    [Fact]
    public void Settings_uses_the_tray_command_and_links_to_Windows_without_uninstalling() => wpf.Run(app =>
    {
        var host = TestHost.CreateHost(); using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        using var themes = new ThemeService(app, System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString(), "theme.txt"));
        var settings = new SettingsViewModel(themes); var view = new SettingsView { DataContext = settings };
        var window = new Window { DataContext = shell, Content = view, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show(); window.UpdateLayout();
            Assert.Equal(new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark, ThemeMode.Amoled }, settings.Choices);
            var fin = System.Windows.Media.Geometry.Parse(global::SyncShark.Core.Contracts.BrandMark.FinPath);
            Assert.Equal(fin.ToString(System.Globalization.CultureInfo.InvariantCulture),
                view.FinPreview.Data?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Same(shell.Tray.PauseResumeCommand, view.PauseResume.Command);
            Assert.Same(settings.OpenInstalledApps, view.InstalledApps.Command);
            Assert.Equal("ms-settings:appsfeatures", view.InstalledApps.CommandParameter);
            Assert.Equal(typeof(SettingsView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, settings.Version);
        } finally { window.Close(); }
    });
}
