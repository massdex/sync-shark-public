using System.Windows.Input;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Notices page: its picker, its set actions and its details.</summary>
[Collection(nameof(WpfCollection))]
public sealed class NoticesPageTests(WpfTestApp wpf)
{
    /// <summary>Refreshing other picker choices must not restart the pending notice read for the selected pair.</summary>
    [Fact]
    public async Task Notices_picker_updates_other_choices_without_cancelling_the_selected_read() {
        Task run=Task.CompletedTask; wpf.Run(_=>run=Exercise()); await run;
        static async Task Exercise() {
            var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {Notices=1}; var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"}};
            var commands=new ReleasedCommandHost([a,b]); commands.Items("a").Add(TestHost.Notice("A notice","Child",null));
            var host=new StatusPairsHost(commands); host.Set(a);
            using var shell=new ShellViewModel(TestHost.CreateHost(),new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host);
            await shell.LoadAsync(); var main=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try {
                main.Show(); shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel);
                var page=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel>(shell.CurrentViewModel); await page.Load;
                Assert.Equal(PairOption.All.PairId,page.SelectedPairId);
                page.SelectedPairId="a"; await page.Load;
                var calls=new System.Collections.Concurrent.ConcurrentQueue<string>(); var held=new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                host.BeforeItems=(q,ct)=>{calls.Enqueue(q.Pair); return q.Pair=="a" && q.GroupBy==null && held.TrySetResult(ct) ? release.Task : Task.CompletedTask;};
                page.Refresh(); var original=page.Load; var token=await held.Task.WaitAsync(TimeSpan.FromSeconds(10)); var before=calls.Count;
                main.UpdateLayout(); var picker=OpenPairFilter(main); picker.IsDropDownOpen=true;
                host.Set(a with {Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Compare)}); await shell.RefreshAsync();
                host.Set(a,b); await shell.RefreshAsync(); main.UpdateLayout();
                Assert.Contains(picker.Items.Cast<PairOption>(),p=>p.PairId=="b"); Assert.Equal("a",picker.SelectedValue);
                Assert.False(token.IsCancellationRequested); Assert.Same(original,page.Load); Assert.False(original.IsCompleted);
                release.TrySetResult(); await original; Assert.Contains(page.ActivityRows,row=>row.Target.Item.Path=="Child"); Assert.Equal(before,calls.Count);
                Assert.Same(PairOption.All,picker.Items[0]);
                picker.SelectedValue="b"; await page.Load; Assert.Equal("b",page.SelectedPairId); Assert.Equal("b",calls.Last());
                picker.SelectedValue=PairOption.All.PairId; await page.Load;
                Assert.Equal(string.Empty,page.SelectedPairId); Assert.Equal("a",Assert.Single(page.ActivityRows).Target.PairId);
                picker.SelectedValue="b"; await page.Load;
                before=calls.Count; b=b with {Notices=2}; host.Set(a,b); await shell.RefreshAsync(); await page.Load; Assert.True(calls.Count>before);
                before=calls.Count; b=b with {Definition=b.Definition with {Rules=b.Definition.Rules with {Exclusions=[new("Parent")]}}};
                host.Set(a,b); await shell.RefreshAsync(); await page.Load; Assert.True(calls.Count>before);
            } finally { release.TrySetResult(); main.Hide(); main.DataContext=null; main.Close(); }
        }
    }

    /// <summary>The details follow the selection.</summary>
    [Fact]
    public async Task Selecting_a_notice_opens_its_shared_details_and_clearing_it_closes_them()
    {
        var host = ReviewRegressionTests.Host(); var external = new RecordingExternalActions();
        var vm = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(host, new RecordingDialogService(), external);
        var retry = DateTimeOffset.Now.AddHours(1).ToUnixTimeMilliseconds();
        var item = new ItemInfo("folder/item", "unknown-code", "First line." + Environment.NewLine + "Full explanation.", 3, retry, Version: "v1");
        host.Items("sample").Add((item, false));
        host.Items("sample").Add((new(null, Text: "Pair issue", NextRetryMs: long.MaxValue), false));
        // The pair row, then the item's row.
        vm.Refresh(); await vm.Load;
        wpf.Run(_ => WithView(new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
        {
            var list = Assert.IsType<ListBox>(view.FindName("NoticeList"));
            var panel = Assert.IsType<ContentControl>(view.FindName("Panel"));
            Assert.False(panel.IsVisible);
            list.SelectedIndex = 1; view.UpdateLayout();
            Assert.True(panel.IsVisible); Assert.Same(view.FindResource("DetailPanel"), panel.ContentTemplate);
            Assert.Same(list.SelectedItem, panel.Content);
            var fields = vm.Detail!.DetailFields.ToDictionary(f => f.Label);
            Assert.Equal(6, fields.Count);
            Assert.Equal(item.Text, fields["Reason"].Value); Assert.Equal("3", fields["Attempts"].Value);
            Assert.Equal("Documents", fields["Pair"].Value); Assert.Equal("v1", fields["Version"].Value);
            Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(retry).ToLocalTime().ToString("G"), fields["Next Retry"].Value);
            fields.Values.Single(f => f.Value == item.Path).Command!.Execute(null);
            Assert.Equal(item.Path, Assert.Single(external.CopiedTexts));
            list.SelectedIndex = 0; view.UpdateLayout();
            Assert.Equal(new[] { "Documents", "Pair issue" }, vm.Detail!.DetailFields.Select(f => f.Value));
            list.UnselectAll(); view.UpdateLayout(); Assert.False(panel.IsVisible);
            list.SelectedIndex = 1; view.UpdateLayout();
            void Click(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
            Click(panel); Assert.Same(list.SelectedItem, vm.Detail); Assert.True(panel.IsVisible);
            Click(Window.GetWindow(view)!); view.UpdateLayout();
            Assert.Null(list.SelectedItem); Assert.False(panel.IsVisible);
            list.SelectedIndex = 1; view.UpdateLayout(); Assert.True(panel.IsVisible);
            panel.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel)!,
                Environment.TickCount, Key.Escape) { RoutedEvent = UIElement.KeyDownEvent });
            view.UpdateLayout(); Assert.Null(list.SelectedItem); Assert.False(panel.IsVisible);
        }));
    }

    /// <summary>Actions for all notices apply to the filtered ones only.</summary>
    [Fact]
    public async Task Set_actions_in_the_title_row_follow_the_filter()
    {
        var host = ReviewRegressionTests.Host();
        host.Items("sample").Add((new("a", "FailLocalInUse", "In use.", Actions: ["retry", "exclude", "ignore", "mute"]), false));
        host.Items("sample").Add((new("n", "FailNameForbidden", "Name.", Actions: ["rename", "swap", "keepDropboxOnly", "ignore", "mute"]), false));
        var vm = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
        vm.Refresh(); await vm.Load;
        Massdex.SyncShark.Desktop.Views.Notices.NoticesView? page = null;
        bool Offered(System.Windows.Input.ICommand command) => Buttons(page!).Any(b => b.IsVisible && b.Command == command && b.CommandParameter == vm.Choices);
        // Unfiltered, only what every notice offers.
        wpf.Run(_ => WithView(page = new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
        {
            Assert.True(Offered(vm.Ignore)); Assert.False(Offered(vm.Retry)); Assert.False(Offered(vm.Exclude)); Assert.False(Offered(vm.Restore));
        }));
        // A filtered subset reveals what it allows. The shown page's buttons listen to the commands, so the choice is made on their thread, as in the app.
        wpf.Run(_ => vm.Choices.Reasons.Single(c => c.Label.StartsWith("Open in another app", StringComparison.Ordinal)).Selected = true); await vm.Load;
        wpf.Run(_ => WithView(page = new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
        {
            Assert.True(Offered(vm.Ignore)); Assert.True(Offered(vm.Retry)); Assert.True(Offered(vm.Exclude)); Assert.False(Offered(vm.Restore));
        }));
    }
}
