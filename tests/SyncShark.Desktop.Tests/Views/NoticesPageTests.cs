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

    /// <summary>Where a notice offers Retry and its pair is paused, the button and the menu entry stay and cannot be pressed; elsewhere Retry is not shown.</summary>
    [Fact]
    public async Task Retry_stays_and_is_disabled_while_its_pair_is_paused()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account");
        var host = new ReleasedCommandHost([pair with { Running = false, Definition = pair.Definition with { Rules = pair.Definition.Rules with { Paused = true } } }]);
        host.Items("p").Add((new("a", "FailLocalInUse", "In use.", Actions: ["retry", "ignore"]), false));
        host.Items("p").Add((new("n", "FailNameForbidden", "Name.", Actions: ["ignore"]), false));
        var vm = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
        vm.Refresh(); await vm.Load;
        void Shown(bool offered) => wpf.Run(_ => WithView(new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
        {
            var button = Buttons(view).Single(b => b.Command == vm.Retry && b.CommandParameter == vm.Choices);
            Assert.Equal(offered, button.IsVisible); Assert.False(button.IsEnabled);
            var more = Assert.Single(Buttons(view), b => b.IsVisible && b.Name == "More");
            var menu = more.ContextMenu!; menu.PlacementTarget = more; menu.IsOpen = true;
            try {
                menu.UpdateLayout();
                var retry = menu.Items.OfType<MenuItem>().Single(i => i.Command == vm.Retry);
                Assert.Equal(offered ? Visibility.Visible : Visibility.Collapsed, retry.Visibility); Assert.False(retry.IsEnabled);
                Assert.Equal(Visibility.Visible, menu.Items.OfType<MenuItem>().Single(i => i.Command == vm.Ignore).Visibility);
                Assert.Equal(Visibility.Collapsed, menu.Items.OfType<MenuItem>().Single(i => i.Command == vm.Exclude).Visibility);
            } finally { menu.IsOpen = false; }
        }));
        foreach (var (search, offered) in new[] { ("a", true), ("n", false) }) { wpf.Run(_ => vm.Search = search); await vm.Load; Shown(offered); }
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

    /// <summary>The restored file belongs to the clicked notice, not the pair in the filter.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Restore_names_the_service_of_the_clicked_notice(bool drive)
    {
        var owner = PairsPageTests.ServicePair(drive);
        var other = PairsPageTests.ServicePair(!drive);
        other = other with { Definition = other.Definition with { Id = "b" } };
        var host = new ReleasedCommandHost([other, owner]);
        var item = new ItemInfo("file", "InfoNewestRemoteWon", "won", Actions: [NoticeOffer.UseThisVersion]);
        host.Items("a").Add((item, false));
        var vm = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
        vm.ShowVisible(other);
        await vm.UseThisVersion.ExecuteAsync(vm.ToRow(owner, item, false).Target);
        Assert.StartsWith(drive ? "Restored this PC's version. The Google Drive version is in the private recovery bin, unless it was online-only."
            : "Restored this PC's version. The Dropbox version is in the private recovery bin, unless it was online-only.", vm.ActionText);
    }

    /// <summary>A notice of a Google Drive pair offers nothing that only Dropbox can do, and its path opens no Dropbox address.</summary>
    [Theory, InlineData("Light", true), InlineData("Dark", true), InlineData("Light", false), InlineData("Dark", false)]
    public async Task A_notice_offers_what_the_service_of_its_pair_can_do(string theme, bool drive)
    {
        var host = new ReleasedCommandHost([PairsPageTests.ServicePair(drive)]);
        host.Items("a").Add((new("Reports/n:", "FailNameForbidden", "Windows cannot use this name.", Actions: drive ? ["ignore", "mute"] : ["rename", "swap", "keepDropboxOnly", "ignore", "mute"]), false));
        host.Items("a").Add((new("Reports/two.txt", "FailChooseVersion", "Both versions stay until you choose.", Actions: drive ? ["chooseDropbox", "ignore", "mute"] : ["chooseDevice", "chooseDropbox", "ignore", "mute"]), false));
        var external = new RecordingExternalActions();
        var vm = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(host, new RecordingDialogService(), external);
        vm.Refresh();
        await vm.Load;
        var name = vm.ActivityRows.Single(row => row.Target.Item.Code == "FailNameForbidden");
        var versions = vm.ActivityRows.Single(row => row.Target.Item.Code == "FailChooseVersion");
        wpf.Run(theme, app => WithView(new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm, Background = (System.Windows.Media.Brush)app.FindResource("Canvas") }, view =>
        {
            vm.Detail = name;
            PairsPageTests.Picture(view, $"Notice-{PairsPageTests.ServiceWord(drive)}-{theme}.png");
            foreach (var row in new[] { name, versions })
            {
                var more = Buttons(view).First(button => button.IsVisible && button.Name == "More" && Equals(button.DataContext, row));
                var menu = more.ContextMenu!;
                menu.PlacementTarget = more;
                menu.IsOpen = true;
                try
                {
                    var kind = row == name ? "NoticeMenu" : "VersionMenu";
                    PairsPageTests.Picture(menu, $"{kind}-{PairsPageTests.ServiceWord(drive)}-{theme}.png");
                    menu.UpdateLayout();
                    if (row == versions)
                    {
                        Assert.Contains(menu.Items.OfType<MenuItem>(), entry => entry.Command == vm.ChooseDropbox && entry.IsVisible && entry.IsEnabled);
                        Assert.Equal(drive ? "Use Google Drive's Version" : "Use Dropbox's Version", menu.Items.OfType<MenuItem>().Single(entry => entry.Command == vm.ChooseDropbox).Header);
                        Assert.Equal(drive ? Visibility.Collapsed : Visibility.Visible, menu.Items.OfType<MenuItem>().Single(entry => entry.Command == vm.ChooseDevice).Visibility);
                    }
                }
                finally { menu.IsOpen = false; }
            }
            vm.Choices.Reasons.Single(c => c.Label.StartsWith("Invalid name", StringComparison.Ordinal)).Selected = true;
        }));
        await vm.Load;
        name.DetailFields.Single(field => field.Value == name.Target.Item.Path).Command!.Execute(null);
        Assert.Multiple(
            () => Assert.Equal(drive ? [] : [DropboxFolderLink.Build("/Folder A/Reports")], external.OpenedLinks),
            () => Assert.Equal(!drive, vm.ChooseDevice.CanExecute(versions.Target)),
            () => Assert.True(vm.ChooseDropbox.CanExecute(versions.Target)),
            () => Assert.True(vm.Ignore.CanExecute(name.Target)),
            () => Assert.True(vm.Ignore.CanExecute(vm.Choices)));
    }
}
