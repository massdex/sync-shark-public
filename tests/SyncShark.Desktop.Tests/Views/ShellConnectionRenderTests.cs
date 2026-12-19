using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.Views.Shell;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Exercise the actual rail containers, including the icon-only rail, across host changes.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ShellConnectionRenderTests(WpfTestApp wpf)
{
    /// <summary>Only Files becomes unavailable, preserving selection, accessible name and the theme's disabled ink.</summary>
    [Theory, InlineData("Light", false), InlineData("Dark", false), InlineData("Light", true), InlineData("Dark", true)]
    public void Files_stays_in_the_rail_until_support_is_withdrawn(string theme, bool selectFiles) => wpf.Run(app => {
        var resources = app.Resources.MergedDictionaries;
        var prior = resources[0];
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        var window = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try {
            resources[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
            Assert.True(shell.LoadAsync().IsCompletedSuccessfully);
            var files = shell.Navigation.Single(n => n.ViewModel is FilesViewModel);
            Assert.Equal("link", shell.Navigation.Single(n => n.ViewModel == shell.PairsPage).IconName);
            if (selectFiles) shell.SelectedNavigation = files;
            window.Show();
            Capture("Connected");
            host.SetReachability(HostReachability.NoAnswer);
            var disabled = Capture("Dropped");
            host.SetReachability(HostReachability.Ok);
            Capture("Recovered");
            host.SetCompatibility(HostCompatibility.Incompatible, "Version mismatch.");
            Capture("Unsupported");
            Assert.True(disabled);

            bool Capture(string state) {
                Assert.True(shell.RefreshAsync().IsCompletedSuccessfully);
                var rail = (ListBox)window.FindName("Rail");
                var toggle = (Button)window.FindName("RailToggle");
                var valid = true;
                foreach (var width in new[] { "Expanded", "Collapsed" }) {
                    window.UpdateLayout();
                    FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, $"{(selectFiles ? "Files" : "Home")}-{state}-{width}", theme);
                    var item = rail.ItemContainerGenerator.ContainerFromItem(files) as ListBoxItem;
                    Assert.True(rail.IsEnabled);
                    if (state == "Dropped")
                        valid &= item is { IsEnabled: false, IsVisible: true } && !item.Focus() && item.IsSelected == selectFiles &&
                            AutomationProperties.GetName(item) == files.Title && item.Foreground == item.FindResource("MutedInkBrush");
                    else if (state == "Unsupported") Assert.Null(item);
                    else Assert.True(item?.IsEnabled);
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                return valid;
            }
        } finally { window.Hide(); window.DataContext = null; window.Close(); resources[0] = prior; }
    });
}
