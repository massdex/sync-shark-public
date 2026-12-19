using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Home;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed partial class ReviewRegressionTests(WpfTestApp wpf)
{
    private static ReleasedCommandHost Host() => new(new[] { TestHost.Pair("sample", "Documents", @"C:\sample", "/Documents", "account") });

    [Fact]
    public async Task Selecting_a_notice_opens_its_shared_details_and_clearing_it_closes_them()
    {
        var host = Host(); var external = new RecordingExternalActions();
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
                Environment.TickCount, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            view.UpdateLayout(); Assert.Null(list.SelectedItem); Assert.False(panel.IsVisible);
        }));
    }

    [Fact]
    public async Task Set_actions_in_the_title_row_follow_the_filter()
    {
        var host = Host();
        host.Items("sample").Add((new("a", "FailLocalInUse", "In use.", Actions: ["retry", "ignore"]), false));
        host.Items("sample").Add((new("n", "FailNameForbidden", "Name.", Actions: ["ignore"]), false));
        var vm = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(host, new RecordingDialogService());
        vm.Refresh(); await vm.Load;
        Massdex.SyncShark.Desktop.Views.Notices.NoticesView? page = null;
        bool Offered(System.Windows.Input.ICommand command) => Buttons(page!).Any(b => b.IsVisible && b.Command == command && b.CommandParameter == vm.Choices);
        // Unfiltered, only what every notice offers.
        wpf.Run(_ => WithView(page = new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
        {
            Assert.True(Offered(vm.Ignore)); Assert.False(Offered(vm.Retry)); Assert.False(Offered(vm.Restore));
        }));
        // A filtered subset reveals what it allows. The shown page's buttons listen to the commands, so the choice is made on their thread, as in the app.
        wpf.Run(_ => vm.Choices.Reasons.Single(c => c.Label.StartsWith("Open in another app", StringComparison.Ordinal)).Selected = true); await vm.Load;
        wpf.Run(_ => WithView(page = new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
        {
            Assert.True(Offered(vm.Ignore)); Assert.True(Offered(vm.Retry)); Assert.False(Offered(vm.Exclude));
        }));
    }

    [Fact]
    public void Pairs_shows_refusals_in_the_page() => wpf.Run(app =>
    {
        var host = Host();
        var vm = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), new Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel(host, new RecordingExternalActions()));
        WithView(new PairsView { DataContext = vm }, view =>
        {
            vm.Pause.Execute(null); vm.Sync.Execute(null);
            AssertVisibleReply(view, vm.ErrorMessage, "Repair is blocked");
            vm.Draft = "invalid rule"; vm.Save.Execute(null);
            AssertVisibleReply(view, vm.ErrorMessage, "must use kind:value");
            vm.SetIncluded(vm.Selected!.Definition,"local","../outside",false).GetAwaiter().GetResult();
            AssertVisibleReply(view, vm.ErrorMessage, "contained relative");
        });
    });

    [Fact]
    public void Recent_activity_actions_share_the_heading_row() => wpf.Run(_ =>
        WithView(new HomeView(), view => {
            var list=(ListBox)view.FindName("RecentList");
            var card=(DockPanel)((Canvas)list.Parent).Parent;
            var header=Assert.IsType<DockPanel>(card.Children[0]);
            var filter=Assert.Single(header.Children.OfType<ComboBox>());
            var open=Assert.Single(header.Children.OfType<Button>());
            var title=Assert.Single(header.Children.OfType<TextBlock>());
            Assert.Same(view.FindResource("IconPicker"),filter.Style);
            Assert.True(title.TranslatePoint(new Point(title.ActualWidth,0),header).X <= filter.TranslatePoint(new Point(),header).X);
            Assert.True(filter.TranslatePoint(new Point(filter.ActualWidth,0),header).X <= open.TranslatePoint(new Point(),header).X);
        }));

    [Fact]
    public void Home_exposes_the_transfer_value_and_name_without_moving_focus() => wpf.Run(_=> {
        var p=TestHost.Pair("pair","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="run",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Upload,
            global::SyncShark.Core.Contracts.Side.Local,global::SyncShark.Core.Contracts.Side.Remote,"Dir/Report.txt","Dir/Report.txt",BytesDone:1,BytesTotal:4)};
        var vm=new HomeViewModel(new ReleasedCommandHost([p]),_ => Task.CompletedTask,_=>{},_=>{});
        vm.ApplyStatus(new(new(ApiResult.Ok),new("peer",1,["pair.get"],HostInfo.Ready,null,1),[p]),false); vm.ShowActivity(true);
        WithView(new HomeView {DataContext=vm}, view=> {
            Window.GetWindow(view).Width=440; view.UpdateLayout();
            var bar=Assert.Single(XamlSmokeTests.FindVisualChildren<ProgressBar>(view),b=>b.Name=="TransferProgress"); Assert.True(bar.IsVisible);
            var peer=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(bar);
            Assert.Equal("Transfer progress: Report.txt",peer.GetName());
            Assert.Equal(25,Assert.IsAssignableFrom<System.Windows.Automation.Provider.IRangeValueProvider>(peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.RangeValue)).Value);
            Assert.False(bar.Focusable); vm.ShowActivity(false);
            view.UpdateLayout(); Assert.False(bar.IsVisible);
        });
    });

    [Fact]
    public void Open_and_copy_target_the_same_escaped_folder_link() => wpf.Run(app =>
    {
        var host = Host(); var external = new RecordingExternalActions();
        var editor = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        WithView(new PairsView {DataContext = editor}, view => {
            editor.OpenRemote.Execute(null); editor.CopyRemote.Execute(null);
            Assert.Equal(DropboxFolderLink.Build(editor.Selected!.Definition.RemoteRoot), Assert.Single(external.OpenedLinks));
            Assert.Equal(Assert.Single(external.CopiedTexts), external.OpenedLinks[0]);
        });
    });

    [Fact]
    public void Startup_refusal_keeps_the_actual_Activity_retry_enabled_and_mutations_disabled() => wpf.Run(app =>
    {
        var host = new FakeHostClient(FakeHostScenario.StartupRefused);
        var statusReads = 0;
        var proxy = new TestHostProxy(host) { StatusHook = ct => { statusReads++; return host.GetStatusAsync(ct); } };
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(proxy, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var window = new Massdex.SyncShark.Desktop.Views.Shell.MainWindow {DataContext = shell, ShowActivated = false, ShowInTaskbar = false};
        try
        {
            window.Show(); shell.SelectedNavigation = shell.Navigation.Single(entry => entry.ViewModel == shell.Runs); window.UpdateLayout();
            var retry = Buttons(window).Single(button => button.IsVisible && button.Command == shell.CheckAgainCommand);
            Assert.True(retry.IsEnabled && retry.Focusable);
            Assert.Same(window.FindResource("LinkButton"), retry.Style);
            var repair = Buttons(window).Single(button => button.Command == shell.Runs.SyncNowCommand); Assert.False(repair.IsEnabled);
            var sends = host.Commands.Sends; var readsBefore = statusReads;
            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(retry);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(sends, host.Commands.Sends); Assert.True(statusReads > readsBefore); Assert.True(shell.HasBanner); Assert.False(shell.Tray.CanAct);
        }
        finally { window.Hide(); window.DataContext = null; window.Close(); }
    });

    [Fact]
    public void A_Dropbox_folder_browser_node_that_fails_to_list_offers_its_inline_Retry() => wpf.Run(_ =>
    {
        var host = Host(); var external = new RecordingExternalActions();
        var page = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        page.SelectPair("sample"); page.Account="missing-account";
        var browser=page.Browser!;
        var window = new DropboxFolderBrowserWindow(page) { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = SystemParameters.VirtualScreenLeft - 1100 };
        try
        {
            window.Show(); window.UpdateLayout();
            var root = browser.Roots.Single(); Assert.True(root.HasError);
            Assert.True(Assert.Single(Buttons(window), b => ReferenceEquals(b.Command, root.Load)).IsVisible);
        }
        finally { window.Close(); }
    });

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button) yield return button;
            foreach (var nested in Buttons(child)) yield return nested;
        }
    }

    private static void WithView(UserControl view, Action<UserControl> test)
    {
        var window = new Window { Content = view, Width = 1000, Height = 680, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = SystemParameters.VirtualScreenLeft - 1100 };
        try { window.Show(); window.UpdateLayout(); test(view); }
        finally { window.Close(); }
    }

    private static void AssertVisibleReply(FrameworkElement view, string? reply, string reason)
    {
        Assert.Contains(reason, reply);
        view.UpdateLayout();
        var line = Assert.IsType<TextBlock>(view.FindName("PageError"));
        Assert.True(line.IsVisible && line.ActualHeight > 0 && line.ActualWidth > 0);
        Assert.Equal(reply, line.Text);
    }

    [Fact]
    public void State_brushes_resolve_in_each_theme() => wpf.Run(app =>
    {
        string[] expected = ["RunningBrush", "AttentionBrush", "PausedBrush", "MutedInkBrush", "FinishedBrush"];
        var merged = app.Resources.MergedDictionaries; var saved = merged[0];
        try
        {
            HashSet<object>? palette = null;
            foreach (var theme in new[] { "Light", "Dark", "Amoled", "HighContrast" })
            {
                merged[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
                var loaded = merged[0].Keys.Cast<object>().ToHashSet();
                Assert.True((palette ??= loaded).SetEquals(loaded), theme);
                foreach (var key in expected)
                {
                    var actual = Assert.IsType<SolidColorBrush>(app.TryFindResource(key));
                    Assert.Equal(byte.MaxValue, actual.Color.A);
                }
            }
        }
        finally { merged[0] = saved; }
    });
}
