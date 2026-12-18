using Massdex.SyncShark.Desktop.Views.Runs;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks the real Activity row template against retained item facts.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ActivityEventRenderTests(WpfTestApp wpf)
{
    private void Render(string theme, Action<App> render) => wpf.Run(app => {
        var resources = app.Resources.MergedDictionaries;
        var prior = resources[0];
        resources[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
        try { render(app); }
        finally { resources[0] = prior; }
    });

    /// <summary>Checks both themes and saves renders when requested.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Activity_rows_show_recorded_folder_file_and_download(string theme) => Render(theme, app => {
        var rows=new StackPanel { Background=(Brush)app.FindResource("Canvas") };
        foreach(var (op,path,fact,icon) in new[]{("DeleteLocal","Archive.zip","\tFolder","folder"),("DeleteLocal","Notes","","file"),("Download","Report.txt","\t5","file")}) {
            var item=RunEvent.Parse($"Effect\t{op}\t{path}\t\tLocal{fact}");
            var row=new RunLineRowViewModel(new(1,"p","log",null,item),new("p","Pair A",true));
            Assert.Equal(icon=="folder",ActivityMatch.Matches(item,new HashSet<string>{"FilterDelete"},new HashSet<FileGroup>{FileGroup.Folders}));
            Assert.False(ActivityMatch.Matches(item,new HashSet<string>{"FilterFolderCreated"},new HashSet<FileGroup>()));
            rows.Children.Add(new ContentControl { Content=row, ContentTemplate=(DataTemplate)app.FindResource("ActivityRow"), Foreground=(Brush)app.FindResource("Ink") });
        }
        rows.Measure(new Size(820,double.PositiveInfinity)); rows.Arrange(new Rect(0,0,820,rows.DesiredSize.Height)); rows.UpdateLayout();
        Assert.Equal(new[]{"folder","file","file"},XamlSmokeTests.FindVisualChildren<CommandGlyph>(rows).Where(g=>g.Name=="ItemIcon").Select(g=>g.IconName));
        FolderChangesRenderTests.PictureFile(rows,"Activity-events",theme);
    });

    /// <summary>Compare the shared Activity view and its filter across navigation, scroll, follow and failure.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Activity_surfaces_follow_the_selected_theme(string theme) => Render(theme, app => {
        var host = TestHost.CreateHost();
        using var vm = new RunsViewModel(host, new SynchronousDispatcher(), host);
        var view = new RunsView { DataContext = vm };
        var id = TestHost.DesignPairId;
        var log = TestHost.DesignAutoSyncLogAsync(host).GetAwaiter().GetResult();
        var facts = host.Pairs.Select(p => p.Definition.Id == id ? p with { CurrentLog = log } : p).ToArray();
        void Picture(Control control, string name, int width = 900, int height = 520) {
            control.Background = (Brush)app.FindResource("Canvas");
            control.Foreground = (Brush)app.FindResource("Ink");
            control.Measure(new Size(width, height));
            control.Arrange(new Rect(0, 0, width, height));
            control.UpdateLayout();
            FolderChangesRenderTests.PictureFile(control, "Activity-" + name, theme);
        }
        vm.ApplyPairsAsync(facts, true).GetAwaiter().GetResult();
        Assert.NotEmpty(vm.Runs);
        Picture(view, "all");
        Assert.True(vm.HasOlder);
        var popupView = new RunsView { DataContext = vm };
        var window = new Window { Content = popupView, Height = 520, Width = 900, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show();
            var header = XamlSmokeTests.FindVisualChildren<global::Massdex.SyncShark.Desktop.Views.Shared.PageHeader>(popupView).Single();
            ((Button)header.Filters.FindName("Funnel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var popup = (System.Windows.Controls.Primitives.Popup)header.Filters.FindName("FilterPopup");
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var panel = (FrameworkElement)popup.Child;
            panel.UpdateLayout();
            Assert.True(((TextBox)header.Filters.FindName("SearchField")).IsVisible);
            Assert.Contains(XamlSmokeTests.FindVisualChildren<Button>(panel), b => b.Command == vm.Previous && b.IsVisible);
            FolderChangesRenderTests.PictureFile(panel, "Activity-popover", theme);
            popup.IsOpen = false;
        } finally { window.Close(); }
        Picture(new ContentControl { Content = vm, ContentTemplate = (DataTemplate)app.FindResource("HistoryFilter") }, "previous", 460, 640);
        vm.SelectPair(id);
        Picture(view, "normal");
        Picture(new ContentControl { Content = vm, ContentTemplate = (DataTemplate)app.FindResource("HistoryFilter") }, "filter", 460, 640);
        vm.Search = vm.Runs.First().Line.Event.Path;
        Picture(view, "filtered");
        vm.SetHomeFilters(ActivityFilter.Runs, ActivityFilter.SevenDays, null);
        vm.ApplyPairsAsync(facts, true, true, id).GetAwaiter().GetResult();
        Picture(view, "home");
        vm.Runs.First(r => r.Run?.Outcome == RunHistory.Completed).ShowEvents!.ExecuteAsync().GetAwaiter().GetResult();
        Picture(view, "detail");
        vm.ApplyPairsAsync(facts, true, true, id, ("Reports", true)).GetAwaiter().GetResult();
        Picture(view, "explorer");
        vm.ClearFilters.Execute(null);
        for (int i = 0; i < RunsViewModel.DisplayLimit; i++) host.EmitLiveLine(log, $"row-{i}", true);
        Assert.Equal(RunsViewModel.DisplayLimit, vm.Runs.Count);
        Picture(view, "live");
        var list = (ListBox)view.FindName("HistoryList");
        list.ScrollIntoView(vm.Runs[^1]);
        Picture(view, "scrolled");
        host.MarkRunLinesRefused(log, "Unavailable");
        vm.ApplyPairsAsync(facts, true, true, id).GetAwaiter().GetResult();
        Assert.NotNull(vm.ReadError);
        Picture(view, "failure");
    });

    /// <summary>Only outward input at a list edge moves history; restoring a scrolled viewport is not another gesture.</summary>
    [Fact]
    public void Wheel_at_either_edge_moves_one_window_without_layout_reentry() => wpf.Run(_ => {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host);
        var log = TestHost.DesignAutoSyncLogAsync(host).GetAwaiter().GetResult();
        for (int i = 0; i < RunsViewModel.DisplayLimit * 2; i++) host.EmitLiveLine(log, $"item-{i}", true);
        using var vm = new RunsViewModel(reader, new SynchronousDispatcher(), reader);
        vm.ApplyPairsAsync(host.Pairs, true, requestedPair: TestHost.DesignPairId).GetAwaiter().GetResult();
        var view = new RunsView { DataContext = vm };
        var window = new Window { Content = view, Height = 360, Width = 900, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show();
            XamlSmokeTests.Settle(window);
            var list = (ListBox)view.FindName("HistoryList");
            var scroll = XamlSmokeTests.FindVisualChildren<ScrollViewer>(list).First();
            var initial = vm.Runs.Select(r => r.Line).ToArray();
            void Wheel(int delta) {
                list.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent
                });
                XamlSmokeTests.Settle(window);
            }
            scroll.ScrollToBottom();
            XamlSmokeTests.Settle(window);
            Assert.Single(reader.ActivityCalls);
            Wheel(-120);
            Assert.NotEqual(initial.Last(), vm.Runs.Last().Line);
            Assert.Equal(2, reader.ActivityCalls.Count);
            Assert.Equal(ActivityRead.Older, reader.ActivityCalls.Last().Action);
            int dropped = reader.ActivityCalls.Last().Prefix!.Length;
            Assert.InRange(dropped, 1, initial.Length - 1);
            Assert.Equal(initial.Skip(dropped), vm.Runs.Take(initial.Length - dropped).Select(r => r.Line));
            scroll.ScrollToTop();
            XamlSmokeTests.Settle(window);
            Wheel(120);
            Assert.Equal(3, reader.ActivityCalls.Count);
            var up = reader.ActivityCalls.Last();
            Assert.Equal(ActivityRead.Newer, up.Action);
            Assert.Equal(initial[dropped - up.Prefix!.Length], vm.Runs[0].Line);
            Assert.True(scroll.VerticalOffset > 0);
            scroll.ScrollToBottom();
            XamlSmokeTests.Settle(window);
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(list)!, Environment.TickCount, System.Windows.Input.Key.PageDown) {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            list.RaiseEvent(key);
            XamlSmokeTests.Settle(window);
            Assert.Equal(4, reader.ActivityCalls.Count);
            Assert.Equal(ActivityRead.Older, reader.ActivityCalls.Last().Action);
        } finally { window.Close(); }
    });
}
