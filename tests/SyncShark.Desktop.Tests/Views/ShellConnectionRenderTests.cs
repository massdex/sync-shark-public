using System.Windows.Automation;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Exercise the actual rail containers, including the icon-only rail, across host changes.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ShellConnectionRenderTests(WpfTestApp wpf)
{
    /// <summary>Only Files becomes unavailable, preserving selection, accessible name and the theme's disabled ink.</summary>
    [Theory, InlineData("Light", false), InlineData("Dark", false), InlineData("Light", true), InlineData("Dark", true)]
    public void Files_stays_in_the_rail_until_support_is_withdrawn(string theme, bool selectFiles) => wpf.Run(theme, app => {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        var window = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try {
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
        } finally { window.Hide(); window.DataContext = null; window.Close(); }
    });

    /// <summary>Every connection panel state draws its title, detail and Start button as stated, in light and dark.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Each_connection_panel_state_draws_its_words_and_start_button(string theme) => wpf.Run(theme, app => {
        const string startReason = "Fixture start reason.";
        const string stopReason = "Fixture stop reason.";
        const string failure = "Fixture start failure.";
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host);
        using var shell = new ShellViewModel(proxy, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        var window = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        var seen = new List<(string Title, string Detail, string? Start, string DrawnTitle, string DrawnDetail, string? DrawnStart)>();
        try {
            host.SetReachability(HostReachability.NotRunning);
            Assert.True(shell.LoadAsync().IsCompletedSuccessfully);
            window.Show();
            Capture("NotRunning", ClientText.Get(ClientKey.HostNotRunningHeading), ClientText.Get(ClientKey.ConnectionNotRunningDetail), true);
            Status("starting", startReason);
            Capture("StartingReason", ClientText.Get(ClientKey.HostUnavailableHeading), startReason, false);
            Status("starting", null);
            Capture("StartingNoReason", ClientText.Get(ClientKey.HostUnavailableHeading), ClientText.Get(ClientKey.StartingHint), false);
            Status("stopping", stopReason);
            Capture("StoppingReason", ClientText.Get(ClientKey.HostUnavailableHeading), stopReason, false);
            proxy.StatusHook = null;
            Assert.True(shell.RefreshAsync().IsCompletedSuccessfully);
            proxy.StartHook = _ => Task.FromResult(new HostStartResult(HostStartStatus.Failed, failure));
            Assert.True(shell.StartHostCommand.ExecuteAsync().IsCompletedSuccessfully);
            Capture("StartFailedNoAnswer", ClientText.Get(ClientKey.HostUnavailableHeading), failure, true);
            proxy.StartHook = _ => {
                Status("starting", startReason);
                return Task.FromResult(new HostStartResult(HostStartStatus.Failed, failure));
            };
            Assert.True(shell.StartHostCommand.ExecuteAsync().IsCompletedSuccessfully);
            Capture("StartFailedAfterStartingAnswer", ClientText.Get(ClientKey.HostUnavailableHeading), startReason, false);
            foreach (var (title, detail, start, drawnTitle, drawnDetail, drawnStart) in seen) {
                Assert.Equal(title, drawnTitle);
                Assert.Equal(detail, drawnDetail);
                Assert.Equal(start, drawnStart);
            }

            void Status(string state, string? reason) {
                proxy.StatusHook = _ => Task.FromResult(new StatusRead(new("ok"), new("fixture", ApiWire.Version, [], state, reason, 0), []));
                Assert.True(shell.RefreshAsync().IsCompletedSuccessfully);
            }
            void Capture(string picture, string title, string detail, bool start) {
                window.UpdateLayout();
                var panel = Assert.Single(XamlSmokeTests.FindVisualChildren<Border>(window), border =>
                    System.Windows.Data.BindingOperations.GetBindingExpression(border, UIElement.VisibilityProperty)?.ParentBinding.Path.Path == nameof(ShellViewModel.ShowConnectionPanel));
                var words = XamlSmokeTests.FindVisualChildren<TextBlock>(panel).Where(text => text.IsVisible && text.ActualWidth > 0 && text.ActualHeight > 0).Select(text => text.Text).ToArray();
                var glyphs = XamlSmokeTests.FindVisualChildren<Button>(panel).Where(button => button.IsVisible && button.ActualWidth > 0)
                    .SelectMany(button => XamlSmokeTests.FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(button)).Where(glyph => glyph.IsVisible).Select(glyph => glyph.IconName).ToArray();
                seen.Add((title, detail, start ? "play" : null, words[0], words[1], glyphs.SingleOrDefault()));
                FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, picture, theme);
            }
        } finally { window.Hide(); window.DataContext = null; window.Close(); }
    });
}
