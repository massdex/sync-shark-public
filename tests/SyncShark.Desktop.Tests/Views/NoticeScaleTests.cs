using Xunit.Abstractions;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.Views.Notices;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class NoticeScaleTests(WpfTestApp wpf, ITestOutputHelper output)
{
    private const string Names = "FailNameForbidden";

    // The two notice layouts exercised by FolderChangesRenderTests.
    [Theory, InlineData(440), InlineData(520)]
    public async Task Notices_load_without_blocking_as_one_flat_list(int height)
    {
        int page = 0;
        wpf.Run(app => page = (int)Math.Ceiling(height / (double)app.FindResource("RoomyActivityRowHeight")));
        // Allow a viewport and a cache page on either side, then double the source without resizing.
        var count = 3 * page + 1;
        var realized = await Realized(count);
        Assert.Equal(realized, await Realized(count * 2));

        async Task<int> Realized(int count)
        {
            var pair = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account");
            var host = new ReleasedCommandHost([pair]);
            for (int i = 0; i < count; i++)
                host.Items("p").Add((new($"Folder/{i % 2}/file{i}", Text: "Rename the file.", Actions: ["retry", "ignore"]), false));
            var vm = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.HoldReplies = release.Task;
            try { wpf.Run(_ => { vm.Refresh(); Assert.True(vm.Reading, $"Refresh returned with {vm.ActivityRows.Count} rows already loaded."); }); }
            finally { release.TrySetResult(); }
            await vm.Load;
            Assert.False(vm.Reading);
            int containers = 0;
            wpf.Run(_ => {
                Assert.Equal($"Rename the file. ({count:N0})", Assert.Single(vm.Choices.Reasons).Label);
                var view = new NoticesView {DataContext=vm, Width=860, Height=height};
                view.Measure(new(860,height)); view.Arrange(new(0,0,860,height)); view.UpdateLayout();
                Assert.Empty(XamlSmokeTests.FindVisualChildren<Expander>(view));
                var list = Assert.IsType<ListBox>(view.FindName("NoticeList"));
                Assert.Equal(count, list.Items.Count);
                Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(1));
                Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(count-1));
                containers = XamlSmokeTests.FindVisualChildren<ListBoxItem>(list).Count();
                Assert.InRange(containers, 1, count - 1);
                output.WriteLine($"{count} notices: {containers} realized containers for {list.Items.Count} rows.");
            });
            return containers;
        }
    }

    [Fact]
    public async Task The_swap_box_opens_before_its_preview_of_1317_names()
    {
        const int count = 1317; // Observed batch that delayed opening the box.
        var inner = new ReleasedCommandHost([TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account")]);
        var lines = new RenameLine[count];
        for (int i = 0; i < count; i++)
        {
            var path = $"Notes/{i:D4} 12:30.txt";
            inner.Items("p").Add((new(path, Names, "Name.", Actions: ["rename", "swap", "ignore"]), false));
            lines[i] = new(path, Names, path, "id:" + path, $"{i:D4} 12_30.txt");
        }
        var host = new NoticeRenameTests.RenamingHost(inner);
        var dialogs = new RecordingDialogService();
        var vm = new NoticesViewModel(host, dialogs, new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        var opened = await NoticeRenameTests.OpenHeldSwap(vm, host, dialogs, lines, form => wpf.Run(_ => Box(form)));
        Assert.Equal(lines.Select(l => (l.Target!, l.NewName!)), opened.Lines.Select(l => (l.Target, l.NewName)));
    }

    /// <summary>The name box being typed in is the same control after the preview its text started.</summary>
    [Fact]
    public Task Typing_a_name_keeps_its_box()
    {
        Task run = Task.CompletedTask;
        wpf.Run(_ => run = Type());
        return run;

        static async Task Type()
        {
            var host = new NoticeRenameTests.RenamingHost(new([]))
            {
                Preview = input => new(ApiResult.Ok, new Page<RenameLine>([.. new[] { "a:", "b:" }.Select((path, i) =>
                    new RenameLine(path, Names, path, "id:" + path, input.Rows.ElementAtOrDefault(i)?.NewName ?? "name"))], null)),
            };
            var form = new RenameForm(host, new("p", [new("a:", Names), new("b:", Names)], true));
            await form.Preview();
            var window = new RenameWindow { DataContext = form, ShowActivated = false };
            try
            {
                window.Show(); window.UpdateLayout();
                TextBox Box() => XamlSmokeTests.FindVisualChildren<TextBox>(window).Single(b => b.DataContext == form.Lines[0]);
                var box = Box();
                box.Text = "n"; await form.Previewing; window.UpdateLayout();
                Assert.Same(box, Box());
                Assert.True(box.IsVisible);
                box.Text = "ne"; await form.Previewing; window.UpdateLayout();
                Assert.Same(box, Box());
                Assert.Equal("ne", form.Lines[0].NewName);
            }
            finally { window.Close(); }
        }
    }

    // The box's content laid out at its own size, without showing a window.
    private static void Box(RenameForm form)
    {
        var window = new RenameWindow { DataContext = form };
        try
        {
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            content.DataContext = form;
            content.Width = window.Width;
            content.Measure(new(window.Width, window.MaxHeight));
            content.Arrange(new(0, 0, window.Width, content.DesiredSize.Height));
            content.UpdateLayout();
            Assert.Empty(Assert.Single(XamlSmokeTests.FindVisualChildren<ListBox>(content)).Items);
        }
        finally { window.Close(); }
    }
}
