using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Home;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed partial class ReviewRegressionTests(WpfTestApp wpf)
{
    private static ReleasedCommandHost Host() => new(new[] { TestHost.Pair("sample", "Documents", @"C:\sample", "/Documents", "account") });

    [Fact]
    public void Pairs_shows_refusals_in_the_page() => wpf.Run(app =>
    {
        var host = Host();
        var vm = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), new Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel(host, new RecordingExternalActions()));
        WithView(new PairsView { DataContext = vm }, view =>
        {
            vm.Pause.Execute(null); vm.Sync.Execute(null);
            AssertVisibleReply(view, vm.Output, "Repair is blocked");
            vm.Draft = "invalid rule"; vm.Save.Execute(null);
            AssertVisibleReply(view, vm.Output, "must use kind:value");
            vm.SetIncluded(vm.Selected!.Definition,"local","../outside",false).GetAwaiter().GetResult();
            AssertVisibleReply(view, vm.Output, "contained relative");
        });
    });

    [Fact]
    public void Home_shows_each_sync_all_result() => wpf.Run(app =>
    {
        var vm = new HomeViewModel(Host(), _ => {}, _ => {}, _ => {});
        WithView(new HomeView { DataContext = vm }, view =>
        {
            vm.SyncAll.Execute(null); AssertVisibleReply(view, vm.Output, "Repair completed: 2 marked for sync");
            vm.Pause.Execute(null); vm.SyncAll.Execute(null); AssertVisibleReply(view, vm.Output, "Repair is blocked");
        });
    });

    [Fact]
    public void Open_and_copy_target_the_same_escaped_folder_link() => wpf.Run(app =>
    {
        var host = Host(); var external = new RecordingExternalActions();
        var editor = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        WithView(new PairsView {DataContext = editor}, view => {
            editor.OpenRemote.Execute(null); editor.CopyRemote.Execute(null);
            Assert.Equal(DropboxFolderLink.Build(editor.Selected!.Definition.RemoteRoot), Assert.Single(external.OpenedDropboxFolders));
            Assert.Equal(Assert.Single(external.CopiedTexts), external.OpenedDropboxFolders[0]);
        });
    });

    [Fact]
    public void Startup_refusal_keeps_the_actual_Activity_retry_enabled_and_mutations_disabled() => wpf.Run(app =>
    {
        var host = new FakeHostClient(FakeHostScenario.StartupRefused);
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var window = new Massdex.SyncShark.Desktop.Views.Shell.MainWindow {DataContext = shell, ShowActivated = false, ShowInTaskbar = false};
        try
        {
            window.Show(); shell.SelectedNavigation = shell.Navigation.Single(entry => entry.ViewModel == shell.Runs); window.UpdateLayout();
            var status = Buttons(window).Single(button => button.IsVisible && button.Name == "Status");
            Assert.True(status.IsEnabled); status.ContextMenu.PlacementTarget = status; status.ContextMenu.IsOpen = true;
            var retry = status.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Command == shell.CheckAgainCommand);
            Assert.True(retry.IsEnabled && retry.Focusable);
            var repair = Buttons(window).Single(button => button.Command == shell.Runs.SyncNowCommand); Assert.False(repair.IsEnabled);
            var sends = host.Commands.Sends;
            var peer = new System.Windows.Automation.Peers.MenuItemAutomationPeer(retry);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(sends, host.Commands.Sends); Assert.True(shell.HasBanner); Assert.False(shell.Tray.CanAct);
        }
        finally { window.Hide(); window.DataContext = null; window.Close(); }
    });

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button) yield return button;
            foreach (var nested in Buttons(child)) yield return nested;
        }
    }

    private static void WithView(UserControl view, Action<UserControl> test)
    {
        var window = new Window { Content = view, Width = 1000, Height = 680, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = SystemParameters.VirtualScreenLeft - 1100 };
        try { window.Show(); window.UpdateLayout(); test(view); }
        finally { window.Close(); }
    }

    private static void AssertVisibleReply(FrameworkElement view, string reply, string reason)
    {
        Assert.Contains(reason, reply);
        view.UpdateLayout();
        var line = Assert.IsType<TextBlock>(view.FindName("CommandFeedback"));
        Assert.True(line.IsVisible && line.ActualHeight > 0 && line.ActualWidth > 0);
        Assert.Equal(reply, line.Text);
    }

    [Fact]
    public void State_brushes_resolve_in_each_theme() => wpf.Run(app =>
    {
        string[] expected = ["RunningBrush", "AttentionBrush", "PausedBrush", "MutedInkBrush", "FinishedBrush"];
        var keys = Enum.GetValues<RunOutcome>().Select(Massdex.SyncShark.Desktop.ViewModels.Runs.RunRowViewModel.RunOutcomeBrushKey)
            .Concat(Enum.GetValues<TrayState>().Select(TrayStateMapper.BrushKey)).ToHashSet();
        Assert.True(keys.SetEquals(expected));
        var merged = app.Resources.MergedDictionaries; var saved = merged[0];
        try
        {
            foreach (var theme in new[] { "Light", "Dark", "Amoled", "HighContrast" })
            {
                merged[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
                foreach (var key in expected)
                {
                    var actual = Assert.IsType<SolidColorBrush>(app.TryFindResource(key));
                    Assert.Equal(byte.MaxValue, actual.Color.A);
                }
            }
        }
        finally { merged[0] = saved; }
    });
}
