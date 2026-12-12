using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Settings Account drives picker shows each connected account's readable name, not its raw connection id.</summary>
[Collection(nameof(WpfCollection))]
public sealed class DriveAccountLabelTests(WpfTestApp wpf)
{
    /// <summary>Renders the Account drives tab and checks its connected-account choices carry the account switcher's names.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Account_drives_picker_labels_each_account_with_its_readable_name(string theme) => wpf.Run(app =>
    {
        var host = TestHost.CreateHost();
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        Assert.Empty(accounts.Names);
        var temp = Directory.CreateTempSubdirectory();
        var resources = app.Resources.MergedDictionaries; var prior = resources[0];
        resources[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
        try
        {
            using var themes = new ThemeService(app, Path.Combine(temp.FullName, "theme.txt"));
            var settings = new SettingsViewModel(themes, host, accounts);
            settings.Drives.Read().GetAwaiter().GetResult();
            var view = new SettingsView { DataContext = settings };
            if (view is Control control) { control.Background = (Brush)app.FindResource("Canvas"); control.Foreground = (Brush)app.FindResource("Ink"); }
            const int width = 900, height = 620;
            view.Width = width; view.Height = height; view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout();
            var tabs = XamlSmokeTests.FindVisualChildren<TabControl>(view).Single();
            tabs.SelectedIndex = 1; view.UpdateLayout();
            var picker = XamlSmokeTests.FindVisualChildren<ComboBox>(view).Single(combo => ReferenceEquals(combo.ItemsSource, settings.Drives.Accounts));
            var labels = XamlSmokeTests.FindVisualChildren<TextBlock>(picker).Select(block => block.Text).ToArray();
            Assert.Contains("Work account", labels);
            Assert.DoesNotContain("acct-work", labels);
            if (Environment.GetEnvironmentVariable("SYNC_SHARK_DRIVE_SCREENSHOTS") is not { } destination) return;
            Directory.CreateDirectory(destination);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(destination, $"DriveAccount-{theme}.png")); png.Save(stream);
        }
        finally { resources[0] = prior; temp.Delete(true); }
    });
}
