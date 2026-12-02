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

public sealed class ReviewRegressionTests
{
    private static ReleasedCommandHost Host() => new(new[] { new ReleasedPair("sample", "Documents", @"C:\sample", "/Documents", "account", "newest") });

    [Fact]
    public void Pairs_shows_refusals_in_the_page() => WpfTestApp.Run(app =>
    {
        var host = Host();
        var vm = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), () => new[] { "account" });
        WithView(new PairsView { DataContext = vm }, view =>
        {
            vm.Pause.Execute(null); vm.Sync.Execute(null);
            AssertVisibleReply(view, vm.Output, "Repair is blocked");
            vm.Draft = "invalid rule"; vm.Save.Execute(null);
            AssertVisibleReply(view, vm.Output, "ignore rule is not valid");
            vm.PathText = "../outside"; vm.Exclude.Execute(null);
            AssertVisibleReply(view, vm.Output, "path must be inside");
        });
    });

    [Fact]
    public void Home_shows_each_sync_all_result() => WpfTestApp.Run(app =>
    {
        var vm = new HomeViewModel(Host(), _ => {}, _ => {}, _ => {});
        WithView(new HomeView { DataContext = vm }, view =>
        {
            vm.SyncAll.Execute(null); AssertVisibleReply(view, vm.Output, "Repair completed");
            vm.Pause.Execute(null); vm.SyncAll.Execute(null); AssertVisibleReply(view, vm.Output, "Repair is blocked");
        });
    });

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
    public void State_brushes_resolve_in_each_theme() => WpfTestApp.Run(app =>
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
