using Massdex.SyncShark.Desktop.Views.Runs;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Home;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks the real Activity row template against retained item facts.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ActivityEventRenderTests(WpfTestApp wpf)
{
    /// <summary>Load fresh templates so earlier renders cannot supply a cached culture.</summary>
    [Theory, InlineData("ActivityHistoryItem"), InlineData("ActivityDayGroup"), InlineData("HistoryFilter")]
    public void Activity_dates_follow_the_user_culture(string key) => wpf.Run(_ => {
        var prior=CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture=new CultureInfo("en-GB",false);
            var day=new DateTime(2026,12,6);
            var row=new { Heading=day, Name=day, PreviousDay=day, HasOlder=true };
            var path=key=="ActivityHistoryItem" ? "Themes/Workspace" : "Views/Shared/ActivityFilter";
            var resources=new ResourceDictionary { Source=new Uri($"/Sync Shark Desktop;component/{path}.xaml",UriKind.Relative) };
            FrameworkElement view=resources[key] switch {
                Style style => new ListBoxItem { Style=style, DataContext=row },
                GroupStyle group => new ContentPresenter { Content=row, ContentTemplate=group.HeaderTemplate },
                DataTemplate filter => new ContentPresenter { Content=row, ContentTemplate=filter },
                _ => throw new InvalidOperationException(key)
            };
            view.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view),t=>t.Text=="06/12/2026");
        } finally { CultureInfo.CurrentCulture=prior; }
    });

    private void Render(string theme, Action<App> render) => wpf.Run(app => {
        var resources = app.Resources.MergedDictionaries;
        var prior = resources[0];
        resources[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
        try { render(app); }
        finally { resources[0] = prior; }
    });

    /// <summary>The Activity lists share the same live file and
    /// keep confirmed changes alongside it.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Working_file_precedes_completed_rows(string theme) => Render(theme,app=>{
        var state=new FakeHostState();
        var commands=ReleasedCommandHost.Sample(state);
        var host=TestHost.CreateHost();
        var id=TestHost.DesignPairId;
        var run=new FakeRunState("current",id,RunHistory.AutoSync,LogLine.Automatic,DateTimeOffset.Now);
        state.Runs.Add(run.RunId,run);
        state.Pairs[id]=state.Pairs[id] with {Activity=new(PairActivityKind.Upload)};
        run.Append(FakeHostSamples.Effect(Op.Download,"Report.txt",Side.Local));
        var prior=PairActivitySlot.Current.Value;
        using var file=new PairActivitySlot.WorkingFile();
        try {
            PairActivitySlot.Current.Value=run.Activity;
            file.Start(Op.Upload,"Draft.pdf",total:2200000);
            file.Update(1200000);
        }
        finally {PairActivitySlot.Current.Value=prior;}
        using var activity=new RunsViewModel(host,new SynchronousDispatcher(),commands) {Viewport=(0,2)};
        activity.ApplyPairsAsync(commands.Pairs,true,requestedPair:id).GetAwaiter().GetResult();
        var home=new HomeViewModel(commands,_=>Task.CompletedTask,_=>{},_=>{},reader:host) {PreviewCapacity=4};
        home.ApplyStatus(host.GetStatusAsync(default).GetAwaiter().GetResult(),false);
        home.ShowActivity(true);
        try {
            Picture(app,theme,new RunsView {DataContext=activity},"Activity",activity.Runs);
            Picture(app,theme,new HomeView {DataContext=home},"Home",home.Recent.Cast<RunLineRowViewModel>());
            using var tray=new Desktop.ViewModels.Tray.TrayViewModel(host,
                new SynchronousDispatcher(),commands,()=>{},()=>{},_=>Task.CompletedTask,()=>{});
            var status=TestHost.ReadStatusAsync(host).GetAwaiter().GetResult() with
                {Pairs=commands.Pairs.Where(p=>p.Definition.Id==id).ToArray()};
            var window=new Desktop.Views.Tray.TrayFlyoutWindow
                {DataContext=tray,ShowActivated=false};
            try {
                var idle=status with
                    {Pairs=[status.Pairs.Single() with {Activity=new(PairActivityKind.Idle)}]};
                tray.ApplyStatus(idle,false,true);
                window.Show();
                XamlSmokeTests.Settle(window);
                tray.RefreshActivity(status, false, status.Pairs);
                XamlSmokeTests.Settle(window);
                FolderChangesRenderTests.PictureFile(
                    (FrameworkElement)window.Content, "Tray-working", theme);
                var first = tray.Activity.Cast<RunLineRowViewModel>().First();
                Assert.True(first.Line.IsWorking);
                Assert.Equal("1.2 MB / 2.2 MB", first.SizeText);
                Assert.Contains(XamlSmokeTests.FindVisualChildren<ProgressBar>(window),
                    bar => bar.Name == "Transfer" && bar.IsVisible && !bar.IsIndeterminate);
                var group = XamlSmokeTests.FindVisualChildren<GroupItem>(window).First();
                var row = XamlSmokeTests.FindVisualChildren<ListBoxItem>(group).First();
                Assert.Same(first, row.Content);
                Assert.Equal(0, row.TranslatePoint(new Point(), group).Y);
                tray.RefreshActivity(idle, false, idle.Pairs);
                XamlSmokeTests.Settle(window);
                FolderChangesRenderTests.PictureFile(
                    (FrameworkElement)window.Content, "Tray-idle", theme);
                Assert.DoesNotContain(tray.Activity.Cast<RunLineRowViewModel>(),
                    r => r.Line.IsWorking);
            } finally {window.Close();}
        } finally {home.ShowActivity(false);}
    });

    private static void Picture(App app,string theme,Control view,string name,IEnumerable<RunLineRowViewModel> rows) {
        var first=rows.First();
        Assert.True(first.Line.IsWorking);
        Assert.Null(first.PrimaryCommand);
        Assert.Null(first.OpenPairCommand);
        Assert.Equal("1.2 MB / 2.2 MB",first.SizeText);
        Assert.Contains(rows,r=>r.IsCompletedEffect);
        view.Background=(Brush)app.FindResource("Canvas");
        view.Foreground=(Brush)app.FindResource("Ink");
        view.Measure(new Size(960,640));
        view.Arrange(new Rect(0,0,960,640));
        view.UpdateLayout();
        Assert.Contains(XamlSmokeTests.FindVisualChildren<ProgressBar>(view),bar=>bar.Name=="Transfer" && bar.Visibility==Visibility.Visible && !bar.IsIndeterminate);
        FolderChangesRenderTests.PictureFile(view,name+"-working",theme);
    }

    /// <summary>Unmeasured and empty files never invent a fraction, and an active rename has no completed actions.</summary>
    [Fact]
    public void Working_metadata_updates_without_replacing_the_row() {
        var item=new RunEvent(RunEventKind.Effect,nameof(Op.MoveLocal),"Dir/new.txt","Dir/old.txt",LogLine.InProgressOutcome);
        var line=new RunLine(1,"p","A",null,item);
        Assert.Equal(nameof(Op.RenameCaseLocal),RunEventText.DisplayOperation(item));
        Assert.False(RunEventText.HasMovePaths(item));
        Assert.Equal(nameof(Op.MoveLocal),RunEventText.DisplayOperation(item with {Detail="old.txt"}));
        Assert.Null(line.Fraction);
        Assert.Null((line with {Event=item with {Size=0},BytesDone=0}).Fraction);
        var row=new RunLineRowViewModel(line with {Event=item with {Size=10}},new("p","Pair A",false));
        var notices=new List<string?>();
        row.PropertyChanged+=(_,e)=>notices.Add(e.PropertyName);
        row.UpdateProgress(row.Line with {BytesDone=5});
        Assert.Equal(0.5,row.Progress);
        Assert.False(row.Indeterminate);
        Assert.Equal([nameof(row.SizeText),nameof(row.Progress),nameof(row.Indeterminate)],notices);
        notices.Clear();
        row.UpdateProgress(row.Line);
        Assert.Empty(notices);
        row.UpdateProgress(row.Line with {BytesDone=11});
        Assert.True(row.Indeterminate);
        Assert.Null(row.SizeText);
    }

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
