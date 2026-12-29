using System;
using System.IO;
using SyncShark.Cli.Shared;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using static Massdex.SyncShark.Desktop.Tests.Services.ReleaseUpdatesTests;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Home;
using Massdex.SyncShark.Desktop.Views.Runs;
using Massdex.SyncShark.Desktop.Views.Settings;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks first reads on Activity, Settings About and Home in both themes.</summary>
[Collection(nameof(WpfCollection))]
public sealed class LoaderRenderTests(WpfTestApp wpf)
{
    /// <summary>Foreground discovery offers a release without downloading it or replacing an unrelated error.</summary>
    [Fact]
    public async Task Foreground_check_keeps_the_offer_when_the_feed_fails()
    {
        Task run = Task.CompletedTask;
        wpf.Run(app => run = CheckAsync(app));
        await run;

        static async Task CheckAsync(App app)
        {
            using var themes = new ThemeService(app, Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "theme.txt"));
            var installed = ReleaseMetadata.Stable(ReleaseUpdates.InstalledVersion?.Split('+')[0]);
            var feed = new Feed { Tag = $"v{installed.Major}.{installed.Minor}.{installed.Build + 1}" };
            using var http = new HttpClient(feed);
            const string error = "Earlier settings error";
            var settings = new SettingsViewModel(themes, new RecordingExternalActions(), "SyncShark", updates: new ReleaseUpdates(http)).Updates;
            settings.ErrorMessage = error;
            bool loaderShown = false;
            settings.PropertyChanged += (_, args) => loaderShown |= args.PropertyName == nameof(settings.Busy) && settings.Busy;
            await settings.Check.ExecuteAsync(EventArgs.Empty);
            var text = settings.Text;
            Assert.Contains(feed.Tag[1..], text);
            Assert.Contains("Public notes", text);
            CheckOffer(1);

            feed.Offline = true;
            await settings.Check.ExecuteAsync(EventArgs.Empty);
            CheckOffer(2);

            feed.Offline = false;
            feed.Body = new StreamContent(new BrokenBody());
            await settings.Check.ExecuteAsync(EventArgs.Empty);
            CheckOffer(3);

            void CheckOffer(int expectedRequests) {
                Assert.Equal(expectedRequests, feed.Calls);
                Assert.False(loaderShown);
                Assert.True(settings.HasOffer);
                Assert.True(settings.Install.CanExecute(null));
                Assert.Equal(text, settings.Text);
                Assert.Equal(error, settings.ErrorMessage);
            }
        }
    }

    /// <summary>An installation whose download fails is one line of the log, with its cause.</summary>
    [Fact]
    public async Task A_failed_installation_is_logged_once()
    {
        using var log = new FailureLog();
        Task run = Task.CompletedTask;
        wpf.Run(app => run = InstallAsync(app));
        await run;
        var logged = Assert.Single(log.Lines(), line => !line.Contains(nameof(SettingsViewModel.CheckForUpdates)));
        Assert.Contains(nameof(HttpRequestException) + ": ", logged);

        static async Task InstallAsync(App app)
        {
            var temp = Directory.CreateTempSubdirectory();
            using var themes = new ThemeService(app, Path.Combine(temp.FullName, "theme.txt"));
            var installed = ReleaseMetadata.Stable(ReleaseUpdates.InstalledVersion?.Split('+')[0]);
            var feed = new Feed { Tag = $"v{installed.Major}.{installed.Minor}.{installed.Build + 1}", SetupResponse = () => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) };
            feed.PrepareManifest();
            using var http = new HttpClient(feed);
            try
            {
                var updates = new SettingsViewModel(themes, new RecordingExternalActions(), "SyncShark", updates: new ReleaseUpdates(http, temp.FullName)).Updates;
                await updates.Check.ExecuteAsync(EventArgs.Empty);
                await updates.Install.ExecuteAsync();
                Assert.StartsWith(ClientText.Get(ClientKey.UpdateFailed), updates.Text);
            }
            finally { temp.Delete(true); }
        }
    }

    /// <summary>The pulse of a loading bar runs only while the bar can be seen.</summary>
    [Fact]
    public void A_loading_bar_moves_only_while_it_can_be_seen() => wpf.Run(_ =>
    {
        var bar = new ProgressBar { Width = 100, Height = 4, IsIndeterminate = true };
        var parent = new Border { Child = bar };
        var window = new Window { Content = parent, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            int Moving()
            {
                XamlSmokeTests.Settle(window);
                return ((Border)bar.Template.FindName("PART_Indicator", bar)).HasAnimatedProperties ? 1 : 0;
            }
            var counts = new List<int> { Moving() };
            parent.Visibility = Visibility.Collapsed;
            counts.Add(Moving());
            parent.Visibility = Visibility.Visible;
            counts.Add(Moving());
            bar.IsIndeterminate = false;
            counts.Add(Moving());
            Assert.Equal([1, 0, 1, 0], counts);
        }
        finally { window.Close(); }
    });

    /// <summary>Checks the visible loading marks while the requests are held.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Loader_screens_render_in_both_themes(string theme)
    {
        var host = TestHost.CreateHost();
        var release = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var about = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            wpf.Run(theme, app =>
            {
                var reader = new TestHostProxy(host) { ActivityRequestHook = (_, ct) => release.Task.WaitAsync(ct), ListLogsHook = (_, ct) => release.Task.WaitAsync(ct) };
                var runs = new RunsViewModel(new SynchronousDispatcher(), reader, new RecordingExternalActions());
                _ = runs.ApplyPairsAsync(host.Pairs, true, requestedPair: TestHost.DesignPairId);
                Picture(new RunsView { DataContext = runs }, "Activity", 900, 520);

                var settings = new SettingsViewModel(new ThemeService(app, Path.Combine(temp.FullName, "theme.txt")), new RecordingExternalActions(), "SyncShark", null,
                    new ReleaseUpdates(new HttpClient(new HangHandler(about))));
                settings.CheckForUpdates.Execute(null);
                Picture(new SettingsView { DataContext = settings }, "SettingsAbout", 900, 620);

                var home = new HomeViewModel(host, _ => Task.CompletedTask, _ => { }, _ => { }, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader: reader);
                home.ShowActivity(true);
                try { Picture(new HomeView { DataContext = home }, "Home", 1200, 760); }
                finally { home.ShowActivity(false); }

                void Picture(FrameworkElement view, string name, int width, int height)
                {
                    if (view is Control control) { control.Background = (Brush)app.FindResource("Canvas"); control.Foreground = (Brush)app.FindResource("Ink"); }
                    view.Width = width; view.Height = height;
                    var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight,
                        WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
                    try
                    {
                        window.Show();
                        if (view is SettingsView)
                        {
                            var tabs = FindVisualChildren<TabControl>(view).Single();
                            tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, ClientText.Get(ClientKey.AboutTab)));
                        }
                        window.UpdateLayout();
                        Assert.True(view.ActualWidth > 0 && view.ActualHeight > 0);
                        if (view is HomeView)
                        {
                            // Check Changes separately: an empty list also uses the inline template.
                            CheckMark(Assert.Single(FindVisualChildren<Control>(view), c => c.GetType() == typeof(Control)
                                && c.Template == view.FindResource("LoadingRows") && c.IsVisible));
                            CheckMark((ListBox)view.FindName("RecentList"));
                        }
                        else
                        {
                            var page = Assert.Single(FindVisualChildren<ContentControl>(view), c => c.IsVisible && c.Template == view.FindResource("PageLoading"));
                            CheckMark(page);
                            Assert.Single(FindVisualChildren<ProgressBar>(page), bar => bar.IsVisible && bar.IsIndeterminate && bar.ActualWidth > 0);
                        }
                        if (Environment.GetEnvironmentVariable("SYNC_SHARK_LOADER_SCREENSHOTS") is not { } destination) return;
                        Directory.CreateDirectory(destination);
                        WpfPng.Save(view, width, height, destination, $"{name}-{theme}.png");
                    }
                    finally { window.Close(); }
                }

                static void CheckMark(Control loader)
                {
                    Assert.Single(FindVisualChildren<Image>(loader), image => image.IsVisible && image.Source != null && image.ActualWidth > 0);
                    Assert.Contains(FindVisualChildren<TextBlock>(loader), text => text.IsVisible && text.ActualHeight > 0 && text.Text == ClientText.Get(ClientKey.LoadingRows));
                }
            });
        }
        finally
        {
            release.SetResult(new(ApiResult.Ok, new Page<RunInfo>([], null)));
            about.SetResult(new HttpResponseMessage());
            temp.Delete(true);
        }
    }

    /// <summary>An HTTP handler whose request never answers, so the About tab stays on its update check.</summary>
    private sealed class HangHandler(TaskCompletionSource<HttpResponseMessage> gate) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => gate.Task.WaitAsync(cancellationToken);
    }
}
