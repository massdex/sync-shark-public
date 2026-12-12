using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Threading.Channels;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Home;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class HomeNoticeLayoutTests(WpfTestApp wpf)
{
    [Fact]
    public async Task Home_layout_does_not_grow_with_the_notice_count()
    {
        const int count = 1000;
        var pair = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account");
        var host = new ReleasedCommandHost([pair]);
        for (int i = 0; i < count; i++)
            host.Items("p").Add((new($"Folder/file{i}", Text: $"Reason {i}.", Actions: ["retry", "ignore"]), false));
        HomeViewModel home = null!; HomeView view = null!;
        wpf.Run(_ => { home = new HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {}); home.ShowActivity(true); });
        await home.Notices.Load;
        wpf.Run(_ => { view = new HomeView { DataContext = home, Width = 840, Height = 600 }; Layout(view); });
        await home.Notices.Load; // the first layout sets PreviewCapacity, which rereads the notices
        wpf.Run(_ => {
            Layout(view);
            var rows = (double)view.FindResource("RoomyActivityRowHeight");
            Assert.InRange(home.PreviewCapacity, 1, (int)Math.Ceiling(view.Height / rows));
            var notices = Assert.IsType<ListBox>(view.FindName("NoticeList"));
            Assert.Equal(count, notices.Items.Count);
            Assert.Null(notices.ItemContainerGenerator.ContainerFromIndex(count - 1));
            home.StopHistory();
        });
    }

    /// <summary>A taller streamed row must not restart the read or replace visible activity with a loader.</summary>
    [Fact]
    public async Task Streamed_rows_do_not_restart_history_when_the_first_row_grows()
    {
        var host = TestHost.CreateHost();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var requests = Channel.CreateBounded<(long After, TaskCompletionSource<ApiResult> Reply)>(1);
        var reader = new TestHostProxy(host) { ReadPageHook = async (target, ct) => {
            var reply = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            await requests.Writer.WriteAsync((target.After, reply), ct);
            return await reply.Task.WaitAsync(ct);
        }};
        HomeView view = null!; HomeViewModel home = null!; ListBox list = null!;
        int reads = 0; double viewport = 0, shortHeight = 0; bool emptied = false;
        wpf.Run(_ => {
            view = new HomeView { Width = 840, Height = 600 }; Layout(view);
            list = (ListBox)view.FindName("RecentList");
            var tall = new DataTrigger { Binding = new Binding(nameof(RunLineRowViewModel.Title)), Value = "tall.txt" };
            tall.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, list.ActualHeight));
            var style = new Style(typeof(ListBoxItem), list.ItemContainerStyle); style.Triggers.Add(tall); list.ItemContainerStyle = style;
            view.DataContext = home = new HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {}, reader: reader);
            Layout(view); home.ShowActivity(true);
        });
        var request = default((long After, TaskCompletionSource<ApiResult> Reply));
        try {
            request = await requests.Reader.ReadAsync(timeout.Token);
            Assert.Equal(0, request.After);
            await Stream(1, "short.txt");
            wpf.Run(_ => {
                Layout(view); reads = reader.HistoryReads; viewport = list.ActualHeight; shortHeight = Top().ActualHeight;
                home.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(home.Recent) && home.Recent.Count == 0) emptied = true; };
            });
            await Stream(2, "tall.txt");
            wpf.Run(_ => {
                Layout(view);
                Assert.Equal(viewport, list.ActualHeight);
                Assert.True(Math.Ceiling(viewport / shortHeight) > Math.Ceiling(viewport / Top().ActualHeight));
                Assert.NotSame(list.FindResource("LoadingRows"), list.Template);
            });
            await Stream(3, "next.txt");
            wpf.Run(_ => {
                Layout(view); Assert.Equal("next.txt", Assert.IsType<RunLineRowViewModel>(Top().Content).Title);
                Assert.Equal(reads, reader.HistoryReads); Assert.False(emptied);
                home.Show = ActivityFilter.AllActivity; // Different feed, same count period; hold the first reply.
                var counts = Assert.Single(XamlSmokeTests.FindVisualChildren<ItemsControl>(view), c => c.ItemsSource == home.Counts);
                Assert.True(home.Reading); Assert.Equal(Visibility.Visible, counts.Visibility); Assert.Equal(3, home.Counts[0].Count);
                home.Period = ActivityFilter.SevenDays;
                Assert.Equal(Visibility.Hidden, counts.Visibility);
            });
        } finally { wpf.Run(_ => home.StopHistory()); }
        ListBoxItem Top() => Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
        async Task Stream(int position, string name) {
            var item = new LogLineInfo(DateTimeOffset.Now, new(RunEventKind.Effect, "Upload", name, "", "ok"));
            request.Reply!.SetResult(new(ApiResult.Ok, new LinePage([item], position, position)));
            request = await requests.Reader.ReadAsync(timeout.Token);
            Assert.Equal(position, request.After);
        }
    }

    /// <summary>Returning through the sidebar recreates the view without restarting history reads.</summary>
    [Fact]
    public void Sidebar_return_recreates_the_view_without_rereading_history() => wpf.Run(_ => {
        var fake=TestHost.CreateHost(); var reader=new TestHostProxy(fake); var row=fake.Pairs.First() with {CurrentLog="log"};
        var commands=new StatusPairsHost(new([row])); commands.Set(row); var status=fake.GetStatusAsync(default).Result;
        reader.StatusHook=_=>Task.FromResult(status with {Pairs=[row],Host=status.Host! with {Methods=[..status.Host.Methods,Massdex.SyncShark.Desktop.Host.HostMethods.HostWatch]}});
        int lists=0,end=1; var offsets=new List<long>(); var now=DateTimeOffset.Now;
        reader.ListLogsHook=(_,_)=>{lists++;return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",now.UtcDateTime,true)],null)));};
        reader.ReadPageHook=(q,_)=>{offsets.Add(q.After);return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([],end,null)));};
        commands.WatchLog=(q,ct)=>q.Position!=end ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(1,end,true))) : new TaskCompletionSource<ApiResult>().Task.WaitAsync(ct);
        using var shell=new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),commands);
        shell.LoadAsync().GetAwaiter().GetResult(); var entry=shell.SelectedNavigation!;
        var page=new ContentPresenter {Width=840,Height=600}; page.SetBinding(ContentPresenter.ContentProperty,new Binding(nameof(shell.CurrentViewModel)){Source=shell});
        Layout(page); shell.WindowShown(true); var first=Assert.Single(XamlSmokeTests.FindVisualChildren<HomeView>(page));
        shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs); Layout(page); var before=lists; offsets.Clear(); end++;
        shell.SelectedNavigation=entry; Layout(page); Assert.NotSame(first,Assert.Single(XamlSmokeTests.FindVisualChildren<HomeView>(page)));
        Assert.Equal(before,lists); Assert.Equal(new long[]{1},offsets);
    });

    private static void Layout(FrameworkElement view)
    {
        view.Measure(new Size(view.Width, view.Height)); view.Arrange(new Rect(0, 0, view.Width, view.Height)); view.UpdateLayout();
    }
}
