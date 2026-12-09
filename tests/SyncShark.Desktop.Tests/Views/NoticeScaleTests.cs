using Xunit.Abstractions;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Views.Notices;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Notices;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class NoticeScaleTests(WpfTestApp wpf, ITestOutputHelper output)
{
    [Theory, InlineData(1000), InlineData(5000)]
    public async Task Notices_load_without_blocking_and_collapse_by_reason(int count)
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account");
        var host = new ReleasedCommandHost([pair]);
        for (int i = 0; i < count; i++)
            host.Items("p").Add((new($"Folder/{i % 2}/file{i}", Text: "Rename the file.", Actions: ["retry", "ignore"]), false));
        var vm = new NoticesViewModel(host, new RecordingDialogService());
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_,e) => { if (e.PropertyName == nameof(vm.Reading) && !vm.Reading) done.TrySetResult(); };
        wpf.Run(_ => { vm.GroupBy = ItemList.ByReason; Assert.True(vm.Reading, $"Refresh returned with {vm.ActivityRows.Count()} rows already loaded."); });
        await done.Task;
        wpf.Run(_ => {
            var group = Assert.IsType<NoticeGroup>(Assert.Single(vm.ActivityRows));
            Assert.Equal("Pair A", group.Subtitle);
            Assert.Equal($"{count} items: Rename the file.", group.Title);
            vm.ToggleGroup.Execute(group);
        });
        await vm.Load;
        wpf.Run(_ => {
            var group = Assert.IsType<NoticeGroup>(vm.ActivityRows[0]);
            var view = new NoticesView {DataContext=vm, Width=860, Height=440};
            view.Measure(new(860,440)); view.Arrange(new(0,0,860,440)); view.UpdateLayout();
            var list = Assert.IsType<ListBox>(view.FindName("NoticeList"));
            Assert.Equal(count+1, list.Items.Count);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(1));
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(count-1));
            int containers = Enumerable.Range(0,list.Items.Count).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) != null);
            output.WriteLine($"{count} items: one group, {containers} realized containers after expanding to {list.Items.Count} list entries.");
            vm.ToggleGroup.Execute(group); Assert.Single(vm.ActivityRows);
        });
    }
}
