using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Home;
using Massdex.SyncShark.Desktop.Views.Runs;
using Massdex.SyncShark.Desktop.Views.Settings;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Renders every screen gui-0125 changes (Activity, Settings About, Home) in both themes.</summary>
[Collection(nameof(WpfCollection))]
public sealed class LoaderRenderTests(WpfTestApp wpf)
{
    /// <summary>Captures each changed screen in its loading state for the gui-0125 before/after renders.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Loader_screens_render_in_both_themes(string theme)
    {
        var host = TestHost.CreateHost();
        var release = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var about = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            wpf.Run(app =>
            {
                var resources = app.Resources.MergedDictionaries; var prior = resources[0];
                resources[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
                try
                {
                    var runs = new RunsViewModel(new TestHostProxy(host) { ReadPageHook = (_, ct) => release.Task.WaitAsync(ct) }, new SynchronousDispatcher(), host);
                    _ = runs.ApplyPairsAsync(host.Pairs, true, requestedPair: TestHost.DesignPairId);
                    Picture(new RunsView { DataContext = runs }, "Activity", 900, 520, theme);

                    var settings = new SettingsViewModel(new ThemeService(app, Path.Combine(temp.FullName, "theme.txt")), "SyncShark", null,
                        new ReleaseUpdates(new HttpClient(new HangHandler(about))));
                    settings.CheckForUpdates.Execute(null);
                    Picture(new SettingsView { DataContext = settings }, "SettingsAbout", 900, 620, theme, about: true);

                    var home = new HomeViewModel(host, _ => Task.CompletedTask, _ => { }, _ => { },
                        reader: new TestHostProxy(host) { ReadPageHook = (_, ct) => release.Task.WaitAsync(ct) }) { PreviewCapacity = 1 };
                    Picture(new HomeView { DataContext = home }, "Home", 1200, 760, theme);
                }
                finally { resources[0] = prior; }

                void Picture(FrameworkElement view, string name, int width, int height, string surface, bool about = false)
                {
                    if (view is Control control) { control.Background = (Brush)app.FindResource("Canvas"); control.Foreground = (Brush)app.FindResource("Ink"); }
                    view.Width = width; view.Height = height;
                    view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout();
                    if (about) { var tabs = FindVisualChildren<TabControl>(view).Single(); tabs.SelectedIndex = 2; view.UpdateLayout(); }
                    Assert.True(view.ActualWidth > 0 && view.ActualHeight > 0);
                    if (Environment.GetEnvironmentVariable("SYNC_SHARK_LOADER_SCREENSHOTS") is not { } destination) return;
                    Directory.CreateDirectory(destination);
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
                    var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(destination, $"{name}-{surface}.png")); png.Save(stream);
                }
            });
        }
        finally
        {
            release.SetResult(new(ApiResult.Ok, new LinePage([], 0, null)));
            about.SetResult(new HttpResponseMessage());
            temp.Delete(true);
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }

    /// <summary>An HTTP handler whose request never answers, so the About tab stays on its update check.</summary>
    private sealed class HangHandler(TaskCompletionSource<HttpResponseMessage> gate) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => gate.Task.WaitAsync(cancellationToken);
    }
}
