using Xunit.Abstractions;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Views.Notices;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class NoticeScaleTests(WpfTestApp wpf, ITestOutputHelper output)
{
    private const string Names = "FailNameForbidden";

    [Theory, InlineData(1000), InlineData(5000)]
    public async Task Notices_load_without_blocking_as_one_flat_list(int count)
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account");
        var host = new ReleasedCommandHost([pair]);
        for (int i = 0; i < count; i++)
            host.Items("p").Add((new($"Folder/{i % 2}/file{i}", Text: "Rename the file.", Actions: ["retry", "ignore"]), false));
        var vm = new NoticesViewModel(host, new RecordingDialogService());
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_,e) => { if (e.PropertyName == nameof(vm.Reading) && !vm.Reading) done.TrySetResult(); };
        wpf.Run(_ => { vm.Refresh(); Assert.True(vm.Reading, $"Refresh returned with {vm.ActivityRows.Count} rows already loaded."); });
        await done.Task;
        wpf.Run(_ => {
            Assert.Equal($"Rename the file. ({count:N0})", Assert.Single(vm.Choices.Reasons).Label);
            var view = new NoticesView {DataContext=vm, Width=860, Height=440};
            view.Measure(new(860,440)); view.Arrange(new(0,0,860,440)); view.UpdateLayout();
            var list = Assert.IsType<ListBox>(view.FindName("NoticeList"));
            Assert.Equal(count, list.Items.Count);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(1));
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(count-1));
            int containers = Enumerable.Range(0,list.Items.Count).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) != null);
            output.WriteLine($"{count} notices: {containers} realized containers for {list.Items.Count} rows.");
        });
    }

    // The Swap box for a set of 1,317 names: the old flow previewed the whole set before the box opened; the box now opens first and the
    // preview fills it. Each flow is timed from the click to a laid-out box; the preview is held until the box is up.
    [Fact]
    public async Task The_swap_box_opens_before_its_preview_of_1317_names()
    {
        const int count = 1317;
        var inner = new ReleasedCommandHost([TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account")]);
        for (int i = 0; i < count; i++) inner.Items("p").Add((new($"Notes/{i:D4} 12:30.txt", Names, "Name.", Actions: ["rename", "swap", "ignore"]), false));
        var host = new PreviewHost(inner, count);
        var vm = new NoticesViewModel(host, new RecordingDialogService());
        vm.Refresh(); await vm.Load;
        var before = Stopwatch.StartNew();
        var old = new RenameForm(host, new("p", [], true, ItemList.ByReason, Names), swap: true);
        await old.Preview();
        wpf.Run(_ => Box(old));
        before.Stop();
        Assert.Equal(count, old.Lines.Length);

        var dialogs = new RecordingDialogService(); var opened = TimeSpan.Zero; var shownEmpty = false;
        var now = new NoticesViewModel(host, dialogs); now.Refresh(); await now.Load;
        var after = Stopwatch.StartNew();
        dialogs.EditRename = form => { wpf.Run(_ => Box(form)); opened = after.Elapsed; shownEmpty = form.Lines.Length == 0; host.Release(); form.Previewing.GetAwaiter().GetResult(); return false; };
        host.Hold();
        await now.Swap.ExecuteAsync(now.Choices);
        Assert.True(shownEmpty, "The box waited for the preview");
        output.WriteLine($"Swap box for {count} names: {before.ElapsedMilliseconds} ms when it waited for the preview, {opened.TotalMilliseconds:F0} ms now.");
    }

    // The box's content laid out at its own size, without showing a window.
    private static void Box(RenameForm form)
    {
        var window = new RenameWindow { DataContext = form }; var content = (FrameworkElement)window.Content; window.Content = null; content.DataContext = form;
        content.Width = window.Width; content.Measure(new(window.Width, window.MaxHeight)); content.Arrange(new(0, 0, window.Width, content.DesiredSize.Height)); content.UpdateLayout();
        window.Close();
    }

    // Answers item.rename previews with one line per row; a held preview waits until released.
    private sealed class PreviewHost(ReleasedCommandHost inner, int count) : IStructuredHost
    {
        private TaskCompletionSource? held;
        public void Hold() => held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => held?.TrySetResult();
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is not ItemRename rename) return await inner.Call(method, input, ct);
            if (held is {} wait) await wait.Task;
            return new(ApiResult.Ok, new Page<RenameLine>([.. Enumerable.Range(0, count).Select(i => $"Notes/{i:D4} 12:30.txt").Select(p => new RenameLine(p, Names, p, "id:" + p, p.Replace(':', '_')[6..]))], null));
        }
    }
}
