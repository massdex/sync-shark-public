using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.Views.Dialogs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Runs;
using Massdex.SyncShark.Desktop.Views.Shell;
using Massdex.SyncShark.Desktop.Views.Tray;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Every window and view loads its real XAML and resources, and a real binding reaches a button.</summary>
public sealed class XamlSmokeTests
{
    [Fact]
    public void Workspace_windows_and_bound_pair_and_run_views_load_with_application_resources()
    {
        WpfTestApp.Run(application =>
        {
            var host = TestHost.CreateHost();
            var shell = new ShellViewModel(host, new SynchronousDispatcher(),
                new RecordingDialogService(), new RecordingExternalActions(), ReleasedCommandHost.Sample());
            shell.LoadAsync().GetAwaiter().GetResult();

            var main = new MainWindow { DataContext = shell };
            var folderPairs = new PairsView { DataContext = shell.PairsPage };
            var runs = new RunsView { DataContext = shell.Runs };
            var detail = new RunDetailView { DataContext = shell.Runs.Detail };
            var add = new AddPairWindow
            {
                DataContext = new AddPairViewModel(ReleasedCommandHost.Sample(), new RecordingDialogService()),
            };
            var status = TestHost.ReadStatusAsync(host).GetAwaiter().GetResult();
            var confirm = new ConfirmWindow(new ConfirmRequest("Title", "Message", "Confirm", "Cancel",
                true));
            var tray = new TrayFlyoutWindow { DataContext = shell.Tray };

            Assert.Equal(414, tray.Width);
            Assert.Equal(620, tray.Height);
            var rail = Assert.IsType<ColumnDefinition>(main.FindName("Sidebar"));
            var toggle = Assert.IsType<Button>(main.FindName("RailToggle"));
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(58, rail.Width.Value);
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(196, rail.Width.Value);

            Layout(folderPairs);
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.Add));
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.SyncAll));

            AssertScrollback(host);
            var placementFlyout = new TrayFlyoutWindow { DataContext = shell.Tray };
            placementFlyout.ShowNearCursor(_ => false);
            Assert.False(placementFlyout.IsVisible);
            placementFlyout.ShowNearCursor(_ => true);
            Assert.True(placementFlyout.IsVisible);
            placementFlyout.Close();
            Layout(runs);
            var selector = Assert.Single(FindVisualChildren<ComboBox>(runs));
            shell.Runs.SyncNowCommand.Execute(null);
            Assert.Equal(FakeHostText.RepairCompleted, shell.Runs.ActionMessage);
            Assert.Same(shell.Runs.SelectedPair, selector.SelectedItem);

            GC.KeepAlive(new object[]
            {
                main, folderPairs, runs, detail, add, confirm, tray,
            });
        });
    }

    private static void Layout(FrameworkElement element)
    {
        element.ApplyTemplate();
        element.Measure(new Size(1200, 800));
        element.Arrange(new Rect(0, 0, 1200, 800));
        element.UpdateLayout();
    }

    private static void AssertScrollback(FakeHostClient host)
    {
        var summary = host.GetRecentRunsAsync(TestHost.DesignPairId, CancellationToken.None)
            .GetAwaiter().GetResult().Runs.Single(run => run.RunId == "run-design-autosync");
        var lines = Enumerable.Range(1, 100)
            .Select(sequence => new RunLine(sequence, "line " + sequence, false))
            .ToArray();
        var proxy = new TestHostProxy(host)
        {
            LinesHook = (_, _, _) => Task.FromResult(new RunLinesResult(
                RunLinesStatus.Available, lines, ChangeOutcome.Done, null)),
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);
        viewModel.LoadAsync().GetAwaiter().GetResult();
        var view = new RunDetailView { DataContext = viewModel };
        var window = new Window
        {
            Width = 900,
            Height = 600,
            Content = view,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        var scroll = FindVisualChildren<ScrollViewer>(view).FirstOrDefault();
        Assert.NotNull(scroll);
        scroll!.ScrollToVerticalOffset(20);
        scroll.UpdateLayout();
        var before = scroll.VerticalOffset;
        Assert.True(before > 0, "The test needs a readable scrollback before the live line.");

        host.EmitLiveLineWithSequence(summary.RunId, 101, "live line");
        Assert.Equal("live line", viewModel.Lines[^1].Text);
        window.UpdateLayout();

        Assert.Equal(before, scroll.VerticalOffset);
        window.Close();
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
