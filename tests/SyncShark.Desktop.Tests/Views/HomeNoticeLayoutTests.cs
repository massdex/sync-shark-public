using System.Windows;
using System.Windows.Controls;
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
        wpf.Run(_ => { home = new HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {}); home.Reload(); });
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

    private static void Layout(FrameworkElement view)
    {
        view.Measure(new Size(view.Width, view.Height)); view.Arrange(new Rect(0, 0, view.Width, view.Height)); view.UpdateLayout();
    }
}
