using System.Windows.Media;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.Views.Runs;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Activity page: its rows, its reads and its messages.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ActivityPageTests(WpfTestApp wpf, Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>A status update or a visit to another page does not start a slow read again.</summary>
    [Fact]
    public async Task Activity_keeps_a_slow_paged_read_through_status_and_navigation()
    {
        var host=TestHost.CreateHost(); var reader=new TestHostProxy(host);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.ActivityRequestHook = async (q, ct) => {
            await release.Task.WaitAsync(ct);
            return await host.Call(HostMethods.For<ActivityRequest>(), q, ct);
        };
        ShellViewModel shell=null!; MainWindow window=null!; NavigationItem activity=null!;
        try {
            wpf.Run(_=>{
                shell=new(reader,new WpfUiDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
                shell.LoadAsync().GetAwaiter().GetResult();
                window=new MainWindow { DataContext=shell, ShowActivated=false, ShowInTaskbar=false }; window.Show();
                shell.Runs.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(shell.Runs.RunsEmptyState) && shell.Runs.RunsEmptyState==null && shell.Runs.Runs.Count>0) finished.TrySetResult(); };
                activity=shell.Navigation.Single(n=>n.ViewModel==shell.Runs); shell.SelectedNavigation=activity;
                shell.RefreshAsync().GetAwaiter().GetResult();
                window.UpdateLayout();
                var list = FindVisualChildren<ListBox>(window).Single(b => b.Name == "HistoryList");
                var activityView = FindVisualChildren<RunsView>(window).Single();
                Assert.Empty(list.Items);
                Assert.Single(reader.ActivityCalls);
                var shown = Assert.Single(FindVisualChildren<ContentControl>(activityView), c => c.IsVisible && ReferenceEquals(c.Template,window.FindResource("PageLoading")));
                shown.ApplyTemplate();
                var body = (FrameworkElement)list.Parent;
                var group = (FrameworkElement)VisualTreeHelper.GetChild(shown,0);
                var centre = group.TranslatePoint(new Point(group.ActualWidth/2,group.ActualHeight/2),body);
                Assert.InRange(Math.Abs(centre.X-body.ActualWidth/2),0,1);
                Assert.InRange(Math.Abs(centre.Y-body.ActualHeight/2),0,1);
                Assert.Equal(ClientText.Get(ClientKey.ActivityReading),shell.Runs.RunsEmptyState);
            });
            release.SetResult();
            await finished.Task;
            wpf.Run(_=>{
                Assert.Null(shell.Runs.RunsEmptyState);
                var nextPass=new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                reader.ActivityRequestHook=(_,ct)=>nextPass.Task.WaitAsync(ct);
                var count = shell.Runs.Runs.Count;
                shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel);
                shell.SelectedNavigation=activity; window.UpdateLayout();
                Assert.Single(reader.ActivityCalls);
                Assert.Equal(count,FindVisualChildren<ListBox>(window).Single(b=>b.Name=="HistoryList").Items.Count);
            });
        } finally { wpf.Run(_=>{shell?.Dispose(); if(window!=null){window.Hide();window.DataContext=null;window.Close();}}); }
    }

    /// <summary>A search without a match says so where the rows would stand.</summary>
    [Fact]
    public void Activity_explains_an_empty_search_in_the_list_area() => wpf.Run(_ =>
    {
        var host=TestHost.CreateHost();
        using var vm=new RunsViewModel(host,new SynchronousDispatcher(),host, new RecordingExternalActions()) { Search="nonmatching search term" };
        vm.ApplyPairsAsync(host.Pairs,true,requestedPair:TestHost.DesignPairId).GetAwaiter().GetResult();
        var view=new RunsView { DataContext=vm };
        XamlSmokeTests.Layout(view);
        var list=(ListBox)view.FindName("HistoryList");
        Assert.Empty(list.Items);
        var message=Assert.Single(FindVisualChildren<TextBlock>((FrameworkElement)list.Parent),t=>t.Text==ClientText.Get(ClientKey.ActivityNoMatch));
        Assert.Equal(Visibility.Visible,message.Visibility);
        Assert.True(message.ActualHeight>0);
    });

    /// <summary>A failed activity read publishes friendly text without losing its diagnostic.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public Task Failed_activity_read_shows_plain_banner_and_logs_the_reason(string theme) {
        Task run=Task.CompletedTask; wpf.Run(_=>run=Check()); return run;
        async Task Check() {
            using var stop=new CancellationTokenSource();
            var directory=System.IO.Directory.CreateTempSubdirectory();
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var uiThread=Environment.CurrentManagedThreadId;
            var fake=TestHost.CreateHost(); using var live=new LiveHost(hostPipe:Guid.NewGuid().ToString(),writeDiagnostic:async (text,settings,ct)=>{
                Assert.NotEqual(uiThread,Environment.CurrentManagedThreadId); Assert.Equal(stop.Token,ct);
                await gate.Task.WaitAsync(ct); await DiagnosticFile.Append(System.IO.Path.Combine(directory.FullName,"fixture.log"),text,settings,ct);
            });
            using var shell=new ShellViewModel(fake,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),live);
            shell.LoadAsync().GetAwaiter().GetResult();
            const string detail="Fixture pipe read failed";
            var wire=new StatusPairsHost(fake.Commands) {
                WatchLog=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(q.Generation+1,null,false){LastStatusChange=q.Generation==1?1:q.Generation+1})),
                PairPage=(_,_)=>throw new System.IO.IOException(detail)
            };
            var main=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
            var resources=Application.Current.Resources.MergedDictionaries; var previous=resources[0];
            try {
                resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
                main.Show(); main.UpdateLayout();
                var watch=live.Logs.WatchDisplays(wire,fake,1,null,stop.Token);
                main.UpdateLayout(); Assert.False(watch.IsCompleted);
                var banner=FindVisualChildren<TextBlock>(main).Single(b=>b.IsVisible && b.Text==shell.BannerText);
                FolderChangesRenderTests.PictureFile((FrameworkElement)banner.Parent,"Activity-read-banner",theme);
                Assert.Equal("Live activity unavailable",banner.Text); Assert.Empty(directory.GetFiles());
                gate.SetResult(); await watch;
                Assert.Contains(detail,System.IO.File.ReadAllText(Assert.Single(directory.GetFiles()).FullName));
            } finally { stop.Cancel(); main.Hide(); main.DataContext=null; main.Close(); directory.Delete(true); resources[0]=previous; }
        }
    }

    /// <summary>New rows neither rebuild the visible ones nor move the selected one away.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_activity_reuses_viewport_containers_and_keeps_the_selected_row_in_view(bool startsNewDay) => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        var pair = TestHost.Pair(TestHost.ReadStatusAsync(host).GetAwaiter().GetResult(), TestHost.DesignPairId);
        var log = TestHost.DesignAutoSyncLogAsync(host).GetAwaiter().GetResult();
        var today = DateTime.Today;
        var seedDay = startsNewDay ? today.AddDays(-1) : today;
        var seeds = Enumerable.Range(0, TestHost.PageSize)
            .Select(i => new RunLine(i, $"seed-{i}", true) with { At = seedDay.AddTicks(i) });
        var lines = seeds.Select((row, i) => row with { Pair = pair.Definition.Id, Log = log, RecordStart = i, RecordEnd = i + 1 }).Reverse().ToList();
        var reader = new TestHostProxy(host) { ActivityRequestHook = (q, _) => {
            var rows = lines.Take(TestHost.PageSize).Select(row => new HistoryRow(row, null, pair.Definition.Name)).ToArray();
            var end = rows[0].Line.RecordEnd!.Value;
            var next = q with { Action = ActivityRead.Older, Growth = null,
                Positions = [new(pair.Definition.Id, log, TestHost.PageSize, 0, end, Current: true)],
                Anchor = rows.Select(r => new HistoryKey(pair.Definition.Id, log, r.Line.RecordStart!.Value, r.Line.RecordEnd!.Value)).ToArray() };
            return Task.FromResult(new ApiResult(ApiResult.Ok, new ActivityPage(rows, next, true)));
        } };
        host.LiveLinesReceived += (_, e) => lines.Insert(0, e.Lines.Single());
        using var vm = new RunsViewModel(reader, new SynchronousDispatcher(), reader, new RecordingExternalActions()) { Period = "SevenDays" };
        vm.ApplyPairsAsync([pair with { CurrentLog = log }], true).GetAwaiter().GetResult();
        var view = new RunsView { DataContext = vm };
        var window = new Window { Content = view, Width = 900, Height = 360, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show(); Settle(window);
            var list = (ListBox)view.FindName("HistoryList");
            Assert.Equal(TestHost.PageSize, list.Items.Count);
            Assert.Equal(seedDay, Assert.Single(vm.Runs,r=>r.Heading.HasValue).Heading);
            var selected = vm.Runs[vm.Runs.Count / 2];
            list.SelectedItem = selected; list.ScrollIntoView(selected); Settle(window);
            var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(selected)!;
            var rowHeight = first.ActualHeight;
            var anchor = first.TranslatePoint(new Point(), list).Y;
            var seen = FindVisualChildren<ListBoxItem>(list).ToHashSet();
            // WPF caches a page on either side of the viewport, including partially visible rows.
            var page = (int)Math.Ceiling(list.ActualHeight / rowHeight) + 1;
            var initial = seen.Count;
            Assert.InRange(initial, 1, 3 * page);
            var afterFirst = initial;
            for (int i = 0; i < 3; i++) {
                var line = host.EmitLiveLineWithSequence(log,TestHost.PageSize+i+1,$"live-{i}",true); Settle(window);
                Assert.Contains(vm.Runs, r => r.Line == line);
                Assert.Equal(startsNewDay ? new[] { today, seedDay } : [seedDay], vm.Runs.Where(r=>r.Heading.HasValue).Select(r=>r.Heading!.Value));
                Assert.Same(selected, list.SelectedItem); Assert.Same(selected, vm.Detail);
                var current = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(selected));
                Assert.InRange(Math.Abs(current.TranslatePoint(new Point(), list).Y - anchor), 0, 1);
                var realized = FindVisualChildren<ListBoxItem>(list).ToArray();
                Assert.InRange(realized.Length, 1, 3 * page);
                seen.UnionWith(realized);
                if (i == 0) afterFirst = seen.Count;
            }
            output.WriteLine($"{list.Items.Count} rows; {initial} initial, {seen.Count} distinct containers; {page} per viewport");
            if (startsNewDay) Assert.Equal(afterFirst, seen.Count); // Only the new group can remount the viewport.
            else Assert.InRange(seen.Count, 1, 3 * page);
        } finally { window.Close(); }
    });

    /// <summary>A row stays short; the full path is in its tooltip.</summary>
    [Fact]
    public void Activity_row_shows_only_leaf_action_and_recorded_size_with_the_path_in_its_tooltip() => wpf.Run(app =>
    {
        const string path = "Projects/A long intermediate directory/Another intermediate directory/Reports/example.txt";
        var row = new RunLineRowViewModel(new(1,"pair","log",null,new global::SyncShark.Cli.Shared.RunEvent(global::SyncShark.Cli.Shared.RunEventKind.Effect,"Upload",path,"","Remote") {Size=0}), new("pair","Pair A"));
        var view = new ContentControl { Content = row, ContentTemplate = (DataTemplate)app.FindResource("ActivityRow"), HorizontalContentAlignment=HorizontalAlignment.Stretch };
        XamlSmokeTests.Layout(view);
        view.Width=400; XamlSmokeTests.Layout(view);
        Assert.Equal("Uploaded to Dropbox",FindVisualChildren<TextBlock>(view).Single(t=>t.Name=="ActionSubtitle").Text);
        Assert.Equal("example.txt",row.Title);
        Assert.Equal(path,FindVisualChildren<Border>(view).Single(b=>b.Name=="Frame").ToolTip);
        Assert.DoesNotContain(FindVisualChildren<TextBlock>(view), e=>e.Text.Contains("Projects"));
        Assert.Equal("0 B",FindVisualChildren<TextBlock>(view).Single(t=>t.Name=="Size").Text);
    });

    /// <summary>The smallest window still shows the pair choice and Repair in full.</summary>
    [Fact]
    public void Minimum_width_keeps_the_activity_selector_and_repair_action_readable() => wpf.Run(app =>
    {
        var host = new FakeHostClient();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow {DataContext = shell, ShowInTaskbar = false, ShowActivated = false};
        try
        {
            main.Width = main.MinWidth; main.Show(); shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs); main.UpdateLayout();
            var page = FindVisualChildren<RunsView>(main).Single();
            var selector = OpenPairFilter(page);
            var repair = FindVisualChildren<Button>(page).Single(b => b.Command == shell.Runs.SyncNowCommand);
            Assert.True(selector.IsTabStop && repair.IsTabStop && repair.ActualWidth > 0);
            Assert.True(selector.IsVisible);
            Assert.True(repair.TranslatePoint(new Point(repair.ActualWidth, 0), page).X <= page.ActualWidth);
            selector.SelectedItem = shell.Runs.PairOptions.Single(item => item.PairId == TestHost.TeamPairId);
            repair.Command.Execute(null); var team=host.Commands.Pairs.Single(row=>row.Definition.Id==TestHost.TeamPairId).Definition; Assert.Equal(team.Name+": "+team.LastError,shell.Runs.ActionMessage);
            main.UpdateLayout();
            var label = FindVisualChildren<TextBlock>(selector).First(t => t.Text == shell.Runs.SelectedPair!.Name);
            var presenter = (ContentPresenter)selector.Template.FindName("SelectedContent", selector);
            var slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(presenter);
            var fullText = new TextBlock { Text = label.Text, FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight };
            fullText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(fullText.DesiredSize.Width <= slot.Width - presenter.Margin.Left - presenter.Margin.Right);
            main.Width = 900; main.UpdateLayout(); Assert.InRange(selector.ActualWidth, fullText.DesiredSize.Width, selector.MaxWidth);
        }
        finally { main.Hide(); main.DataContext = null; main.Close(); }
    });

    /// <summary>After a refused start the window shows the reason, and nothing on Activity can be pressed or sends an action.</summary>
    [Fact]
    public void Startup_refusal_disables_Activity_and_sends_no_action() => wpf.Run(app =>
    {
        var host = new FakeHostClient(FakeHostScenario.StartupRefused);
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var window = new Massdex.SyncShark.Desktop.Views.Shell.MainWindow {DataContext = shell, ShowActivated = false, ShowInTaskbar = false};
        try
        {
            window.Show(); shell.SelectedNavigation = shell.Navigation.Single(entry => entry.ViewModel == shell.Runs); window.UpdateLayout();
            Assert.False(FindVisualChildren<RunsView>(window).Single().IsEnabled);
            var repair = Buttons(window).Single(button => button.Command == shell.Runs.SyncNowCommand); Assert.False(repair.IsEnabled);
            var sends = host.Commands.Sends;
            repair.Command.Execute(null);
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(sends, host.Commands.Sends); Assert.True(shell.HasBanner); Assert.False(shell.Tray.CanAct);
        }
        finally { window.Hide(); window.DataContext = null; window.Close(); }
    });
}
