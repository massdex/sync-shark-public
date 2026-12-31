using System.Windows.Media;
using Massdex.SyncShark.Desktop.ViewModels.Tray;
using Massdex.SyncShark.Desktop.Views.Tray;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Views.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.Views.Notices;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks first reads on real Connections and tray surfaces.</summary>
[Collection(nameof(WpfCollection))]
public sealed class RootLoadingTests(WpfTestApp wpf)
{
    private sealed class PendingRead<TRequest> : IStructuredHost
    {
        public TaskCompletionSource<ApiResult> Reply { get; } = new();
        public IReadOnlyCollection<PairInfo> Pairs => [];
        public string? UnavailableReason => null;
        public event Action? Changed { add {} remove {} }
        public Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) =>
            input is TRequest ? Reply.Task : throw new InvalidOperationException(method);
    }

    /// <summary>The first tray read fills the feed body with the page loader until settlement.</summary>
    [Theory, InlineData("Light", false), InlineData("Dark", false), InlineData("HighContrast", false),
     InlineData("Light", true), InlineData("Dark", true), InlineData("HighContrast", true)]
    public void First_tray_read_centers_the_page_loader_then_shows_the_empty_state(string theme, bool notices) => wpf.Run(theme, app =>
    {
        var host = TestHost.CreateHost();
        var held = new PendingRead<ItemList>();
        var reply = held.Reply;
        var reader = new TestHostProxy(host) { ActivityRequestHook = (_, _) => reply.Task };
        using var tray = new TrayViewModel(reader, new SynchronousDispatcher(), notices ? held : reader, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(TestHost.ReadStatusAsync(host).GetAwaiter().GetResult(), false, true);
        var window = new TrayFlyoutWindow { DataContext = tray, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            if (notices) tray.ToggleNotices.Execute(null);
            window.Show(); window.UpdateLayout(); Assert.True(notices ? tray.Notices!.Reading : tray.Reading);
            FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, notices ? "Tray-Notices-loading" : "Tray-Activity-loading", theme);
            var list = Assert.Single(XamlSmokeTests.FindVisualChildren<ListBox>(window), l => l.IsVisible);
            AssertCentered(list, list);
            reply.SetResult(new(ApiResult.Ok, notices ? new Page<ItemInfo>([], null)
                : new ActivityPage([], new(ActivityRead.Open, new(default, default, ActivityFilter.DefaultShow, "", [], []), Positions: []), false)));
            Assert.True(SpinWait.SpinUntil(() =>
            {
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                return !(notices ? tray.Notices!.Reading : tray.Reading)
                    && !XamlSmokeTests.FindVisualChildren<ProgressBar>(list).Any(p => p.IsVisible);
            }, TimeSpan.FromSeconds(5)));
            Assert.Null(tray.FeedError);
            Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(list), t => t.IsVisible && t.Text == ClientText.Get(notices ? ClientKey.EmptyNotices : ClientKey.ActivityNoMatch));
            FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, notices ? "Tray-Notices-empty" : "Tray-Activity-empty", theme);
            if (!notices) return;
            tray.Search = "absent"; ShowsNoMatch(window);
            var page = new NoticesViewModel(held, new RecordingDialogService(), new RecordingExternalActions());
            window.Content = new NoticesView { DataContext = page }; window.UpdateLayout();
            Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(window), t => t.IsVisible && t.Text == ClientText.Get(ClientKey.EmptyNotices));
            page.Search = "absent"; ShowsNoMatch(window);
        }
        finally { reply.TrySetCanceled(); window.Close(); }
    });

    private static void ShowsNoMatch(Window window)
    {
        window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout();
        var shown = XamlSmokeTests.FindVisualChildren<TextBlock>(window).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
        Assert.Contains("No notices match the filter.", shown); Assert.DoesNotContain(ClientText.Get(ClientKey.EmptyNotices), shown);
    }

    private static void AssertCentered(FrameworkElement view, FrameworkElement body)
    {
        Assert.Single(XamlSmokeTests.FindVisualChildren<ProgressBar>(view), p => p.IsVisible && p.IsIndeterminate);
        // The whole page loader is centered: its root panel, which holds the fin-and-bar mark and any words below it.
        var panel = Assert.Single(XamlSmokeTests.FindVisualChildren<StackPanel>(view), s => s.IsVisible && s.TemplatedParent is ContentControl {Template: var t} && t == Application.Current.FindResource("PageLoading"));
        var center = panel.TranslatePoint(new Point(panel.ActualWidth / 2, panel.ActualHeight / 2), body);
        Assert.InRange(Math.Abs(body.ActualWidth / 2 - center.X), 0, 1);
        Assert.InRange(Math.Abs(body.ActualHeight / 2 - center.Y), 0, 1);
    }

    /// <summary>An empty account read has a centered loader, not a child row or an empty message.</summary>
    [Theory, InlineData("Light"), InlineData("Dark"), InlineData("HighContrast")]
    public void First_account_read_centers_the_page_loader_then_shows_the_empty_state(string theme) => wpf.Run(theme, app =>
    {
        var host = new PendingRead<AccountList>();
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        var view = new ConnectionsView { DataContext = accounts };
        var window = new Window { Content = view, Width = 900, Height = 520, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            view.Background = (Brush)app.FindResource("Canvas");
            var read = accounts.LoadAccounts();
            window.Show(); window.UpdateLayout();
            FolderChangesRenderTests.PictureFile(view, "Connections-loading", theme);
            AssertCentered(view, Assert.IsType<ScrollViewer>(((DockPanel)view.Content).Children.Cast<UIElement>().Last()));
            host.Reply.SetResult(new(ApiResult.Ok, Array.Empty<AccountInfo>()));
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(read.IsCompletedSuccessfully);
            window.UpdateLayout();
            Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<ProgressBar>(view), p => p.IsVisible);
            Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view), t => t.IsVisible && t.Text == ClientText.Get(ClientKey.EmptyAccounts));
        }
        finally { host.Reply.TrySetCanceled(); window.Close(); }
    });
}
