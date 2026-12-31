using System.IO;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Settings Account drives picker shows each connected account's readable name, not its raw connection id.</summary>
[Collection(nameof(WpfCollection))]
public sealed class DriveAccountLabelTests(WpfTestApp wpf)
{
    /// <summary>Renders the Account drives tab and checks its connected-account choices carry the account switcher's names.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Account_drives_picker_labels_each_account_with_its_readable_name(string theme) => wpf.Run(theme, app =>
    {
        var host = new DriveSettingsTests.Source { Drives = [new(TestHost.WorkAccountId, null, false, null, null), new("personal", null, false, null, null)] };
        host.Facts[TestHost.WorkAccountId] = new(TestHost.WorkAccountId, "Work account");
        host.Facts["personal"] = new("personal");
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        Assert.Empty(accounts.Names);
        var temp = Directory.CreateTempSubdirectory();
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
            tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, ClientText.Get(ClientKey.AccountDrives)));
            view.UpdateLayout();
            var picker = XamlSmokeTests.FindVisualChildren<ComboBox>(view).Single(combo => ReferenceEquals(combo.ItemsSource, settings.Drives.Accounts));
            var labels = XamlSmokeTests.FindVisualChildren<TextBlock>(picker).Select(block => block.Text).ToArray();
            Assert.Contains("Work account", labels);
            Assert.DoesNotContain("acct-work", labels);
            var drives = settings.Drives;
            var letter = XamlSmokeTests.FindVisualChildren<ComboBox>(view).Single(combo => ReferenceEquals(combo.ItemsSource, drives.Letters));
            var title = XamlSmokeTests.FindVisualChildren<TextBox>(view).Single(box => box.Text == drives.Title);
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
            drives.Selected = drives.Accounts[1]; view.UpdateLayout();
            Assert.Contains("personal", XamlSmokeTests.FindVisualChildren<TextBlock>(picker).Select(block => block.Text));
            State("Other", "Not mounted", true, false);

            void State(string name, string status, bool canEnable, bool canDisable)
            {
                view.UpdateLayout();
                Assert.Equal(canEnable, enable.IsEnabled); Assert.Equal(canDisable, disable.IsEnabled); Assert.True(refresh.IsEnabled);
                // The letter and the name of a drive that is on cannot be typed to no effect.
                Assert.Equal(canEnable, letter.IsEnabled); Assert.Equal(canEnable, title.IsEnabled);
                var loaders = XamlSmokeTests.FindVisualChildren<ContentControl>(view).Where(c => c.Template == view.FindResource("PageLoading") && c.Visibility == Visibility.Visible);
                if (name == "Setup") Assert.Equal(status, Assert.Single(loaders).Content);
                else Assert.Empty(loaders);
                Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view), text => text.Text == status && text.ActualHeight > 0);
                if (Environment.GetEnvironmentVariable("SYNC_SHARK_DRIVE_SCREENSHOTS") is not { } destination) return;
                Directory.CreateDirectory(destination);
                WpfPng.Save(view, width, height, destination, $"DriveAccount-{name}-{theme}.png");
            }
        }
        finally { temp.Delete(true); }
    });
}
