using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;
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
        var host = new DriveSettingsTests.Source { Drives = [new(TestHost.WorkAccountId, null, false, null, null), new("personal", null, false, null, null)] };
        host.Facts[TestHost.WorkAccountId] = new(TestHost.WorkAccountId, "Work account");
        host.Facts["personal"] = new("personal", "Personal account");
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        Assert.Empty(accounts.Names);
        var temp = Directory.CreateTempSubdirectory();
        var resources = app.Resources.MergedDictionaries; var prior = resources[0];
        resources[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
        try
        {
            using var themes = new ThemeService(app, Path.Combine(temp.FullName, "theme.txt"));
            var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host, accounts);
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
            var drives = settings.Drives;
            var buttons = XamlSmokeTests.FindVisualChildren<Button>(view).ToArray();
            var enable = buttons.Single(b => b.Command == drives.Enable);
            var disable = buttons.Single(b => b.Command == drives.Disable);
            var refresh = buttons.Single(b => b.Command == drives.Refresh);
            State("Off", "Not mounted", true, false);
            var pending = drives.Enable.ExecuteAsync();
            State("Setup", "Setting up drive…", false, false);
            host.Drives[0] = host.Drives[0] with { Preference = new(drives.Letter!.Value, drives.Title), Mounted = true };
            host.SetReply.SetResult(new(ApiResult.Ok, host.Drives[0]));
            app.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.Background);
            Assert.True(pending.IsCompletedSuccessfully);
            State("On", "Mounted", false, true);

            void State(string name, string status, bool canEnable, bool canDisable)
            {
                view.UpdateLayout();
                Assert.Equal(canEnable, enable.IsEnabled); Assert.Equal(canDisable, disable.IsEnabled); Assert.True(refresh.IsEnabled);
                var loaders = XamlSmokeTests.FindVisualChildren<ContentControl>(view).Where(c => c.Template == view.FindResource("PageLoading") && c.Visibility == Visibility.Visible);
                if (name == "Setup") Assert.Equal(status, Assert.Single(loaders).Content);
                else Assert.Empty(loaders);
                Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view), text => text.Text == status && text.ActualHeight > 0);
                if (Environment.GetEnvironmentVariable("SYNC_SHARK_DRIVE_SCREENSHOTS") is not { } destination) return;
                Directory.CreateDirectory(destination);
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(destination, $"DriveAccount-{name}-{theme}.png")); png.Save(stream);
            }
        }
        finally { resources[0] = prior; temp.Delete(true); }
    });
}
