using System.Windows.Controls.Primitives;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Runs;
using Massdex.SyncShark.Desktop.Views.Shared;
using Massdex.SyncShark.Desktop.Views.Tray;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The title row that every page and the tray share, with its filters.</summary>
[Collection(nameof(WpfCollection))]
public sealed class PageHeaderTests(WpfTestApp wpf)
{
    /// <summary>The page headers are alike, and a short time shows its exact form.</summary>
    [Fact]
    public void Every_page_ends_in_the_same_account_picker_and_activity_time_has_an_exact_tooltip() => wpf.Run(app =>
    {
        var host = TestHost.CreateHost();
        var dir = System.IO.Directory.CreateTempSubdirectory();
        using var theme = new ThemeService(app, System.IO.Path.Combine(dir.FullName, "theme.txt"));
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands,theme);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        var tray = new TrayFlyoutWindow { DataContext = shell.Tray };
        try {
            main.Show();
            foreach (var page in shell.Navigation) {
                shell.SelectedNavigation = page; main.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle); main.UpdateLayout(); var header = CheckHeader(main);
                if (page.ViewModel == shell.Accounts) {
                    var picker = (ComboBox)header.FindName("Account");
                    picker.SetCurrentValue(ComboBox.SelectedValueProperty,TestHost.WorkAccountId); main.UpdateLayout();
                    Assert.Equal(TestHost.WorkAccountId,shell.SelectedAccountId);
                    var buttons = FindVisualChildren<Button>(main).Where(b => b.Command == shell.Accounts.RefreshAccount);
                    Assert.Equal(TestHost.WorkAccountId, Assert.Single(buttons).CommandParameter);
                    picker.SetCurrentValue(ComboBox.SelectedValueProperty,string.Empty); main.UpdateLayout();
                    Assert.Equal(shell.Accounts.Rows.Select(r => r.Id), buttons.Select(b => b.CommandParameter));
                }
                var account = (ComboBox)header.FindName("Account");
                var device = Assert.Single(FindVisualChildren<ComboBox>(main), c => c.IsVisible && System.Windows.Automation.AutomationProperties.GetName(c) == ClientText.Get(ClientKey.DeviceChoice));
                Assert.True(device.TranslatePoint(new Point(device.ActualWidth,0),header).X <= account.TranslatePoint(new Point(),header).X);
                if (page.ViewModel != shell.Runs) continue;
                Assert.Null(header.AfterAccount);
                var list = FindVisualChildren<ListBox>(main).Single(b => b.Name == "HistoryList");
                var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                var time = FindVisualChildren<TextBlock>(row).Single(b => b.Name == "Time");
                var activity = Assert.IsType<RunLineRowViewModel>(row.Content);
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(row);
                Assert.Equal($"{activity.Title} {activity.Subtitle}",peer.GetName());
                Assert.Equal(activity.TimeText,time.Text); Assert.NotNull(activity.At);
                Assert.Equal(activity.At.Value.LocalDateTime.ToString("G"),time.ToolTip); Assert.True(time.IsVisible);
            }
            XamlSmokeTests.Layout((FrameworkElement)tray.Content); var trayHeader=CheckHeader((FrameworkElement)tray.Content);
            trayHeader.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); // The flyout is laid out here, not opened.
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)trayHeader.FindName("Devices")).Visibility);
            Assert.IsType<System.Windows.Controls.Image>(trayHeader.Icon); Assert.Equal(shell.Tray.HeaderStatus,trayHeader.StatusText); Assert.NotNull(trayHeader.SearchLabel);
            Assert.Same(trayHeader.FindResource("ActivityFilter"),trayHeader.FilterTemplate);
            // Notices apply only the pair and the search, so the flyout offers only those for them.
            shell.Tray.ToggleNotices.Execute(null); Assert.Same(trayHeader.FindResource("PairFilter"),trayHeader.FilterTemplate);
            shell.Tray.ToggleNotices.Execute(null); Assert.Same(trayHeader.FindResource("ActivityFilter"),trayHeader.FilterTemplate);
            var title = (TextBlock)trayHeader.FindName("Heading");
            var brand = FindVisualChildren<TextBlock>(main).Single(b => b.Style == main.FindResource("BrandTitle"));
            Assert.Equal(brand.FontSize,title.FontSize); Assert.Equal(brand.FontWeight,title.FontWeight);
            Assert.Equal(TextWrapping.NoWrap,title.TextWrapping);
            var fin = Assert.IsType<System.Windows.Controls.Image>(trayHeader.Icon);
            Assert.Same(FindVisualChildren<System.Windows.Controls.Image>(main).Single(i => i.TemplatedParent is null && i.Style == main.FindResource("BrandFin")).Style,fin.Style);
            Assert.True(((TextBlock)trayHeader.FindName("Heading")).DesiredSize.Width <= trayHeader.ActualWidth);
            shell.Runs.Search="sample"; shell.Runs.Period="ThirtyDays"; shell.Runs.ClearFilters.Execute(null);
            Assert.Empty(shell.Runs.Search); Assert.False(shell.Runs.FilterActive);
            var notices=shell.Navigation.Select(n=>n.ViewModel).OfType<Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel>().Single();
            notices.Search="sample"; notices.Ignored=true; notices.ClearFilters.Execute(null); Assert.Empty(notices.Search); Assert.False(notices.FilterActive);
            shell.Tray.Search="sample"; shell.Tray.Show="Runs"; shell.Tray.Period="ThirtyDays"; shell.Tray.SelectedPair=shell.Tray.PairOptions.Last();
            shell.Tray.ClearFilters.Execute(null); Assert.Empty(shell.Tray.Search); Assert.False(shell.Tray.FilterActive);
        } finally {
            main.Hide(); main.DataContext = null; main.Close(); tray.Close();
            dir.Delete(true);
        }
        static PageHeader CheckHeader(DependencyObject page) {
            var header = Assert.Single(FindVisualChildren<PageHeader>(page));
            Assert.Equal(header.StatusText, ((TextBlock)header.FindName("Heading")).ToolTip);
            var account = (ComboBox)header.FindName("Account");
            var last = header.AfterAccount ?? account;
            if (header.AfterAccount != null) {
                Assert.Equal(ClientText.Get(ClientKey.AppSubtitle), header.Subtitle);
                var funnel = (Button)header.Filters.FindName("Funnel");
                Assert.True(funnel.TranslatePoint(new Point(funnel.ActualWidth,0),header).X <= header.AfterFilter!.TranslatePoint(new Point(),header).X);
                Assert.True(account.TranslatePoint(new Point(account.ActualWidth,0),header).X <= last.TranslatePoint(new Point(),header).X);
            }
            Assert.InRange(Math.Abs(header.ActualWidth - last.TranslatePoint(new Point(last.RenderSize.Width + ((FrameworkElement)last).Margin.Right, 0), header).X), 0, 1);
            Assert.Equal(32, FindVisualChildren<ToggleButton>(account).Single().ActualWidth);
            return header;
        }
    });

    /// <summary>The two choices work alike on every page.</summary>
    [Fact]
    public void Show_and_period_pickers_own_their_items_and_write_back_on_every_page() => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        var status = TestHost.ReadStatusAsync(host).GetAwaiter().GetResult();
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        home.ApplyStatus(status,false);
        using var runs = new RunsViewModel(new SynchronousDispatcher(),host, new RecordingExternalActions()) { RetentionDays = 14 };
        runs.ApplyPairsAsync(status.Pairs,true,scope:("docs",true)).GetAwaiter().GetResult();
        using var trayModel = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(host,new SynchronousDispatcher(),host.Commands,()=>{},_ => Task.CompletedTask,()=>{}, new RecordingDialogService(), new RecordingExternalActions());
        trayModel.ApplyStatus(status,false,true);
        var homeView = new Massdex.SyncShark.Desktop.Views.Home.HomeView { DataContext = home };
        var runsView = new RunsView { DataContext = runs };
        var homeWindow = new Window { Content = homeView, Width = 1200, Height = 800, ShowActivated = false, ShowInTaskbar = false };
        var runsWindow = new Window { Content = runsView, Width = 1200, Height = 800, ShowActivated = false, ShowInTaskbar = false };
        var tray = new TrayFlyoutWindow { DataContext = trayModel, ShowActivated = false };
        try {
            homeWindow.Show(); runsWindow.Show(); tray.Show();
            ComboBox[] Pickers(FrameworkElement root) => [.. new[] { "ActivityShow", "ActivityPeriod" }.Select(key => FindVisualChildren<ComboBox>(root).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == ClientText.Get(key)))];
            var runsHeader = FindVisualChildren<PageHeader>(runsView).Single();
            OpenPairFilter(runsView); OpenPairFilter((FrameworkElement)tray.Content);
            var pages = new (ComboBox[] Boxes, Func<string> Show, Func<string> Period, bool Retention)[] {
                (Pickers(homeView), () => home.Show, () => home.Period, false),
                (Pickers(((Popup)runsHeader.Filters.FindName("FilterPopup")).Child as FrameworkElement ?? runsView), () => runs.Show, () => runs.Period, true),
                (Pickers((FrameworkElement)((Popup)FindVisualChildren<PageHeader>((FrameworkElement)tray.Content).Single().Filters.FindName("FilterPopup")).Child), () => trayModel.Show, () => trayModel.Period, false),
            };
            var items = new List<ComboBoxItem>();
            foreach (var page in pages) {
                foreach (var box in page.Boxes) {
                    box.IsDropDownOpen = true; box.UpdateLayout(); box.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    foreach (var item in box.Items.Cast<ComboBoxItem>()) {
                        items.Add(item);
                        bool retention = Equals(item.Tag, global::SyncShark.Cli.Shared.Api.ActivityFilter.Retention);
                        Assert.Equal(!retention || page.Retention, item.Visibility == Visibility.Visible);
                        if (item.Visibility == Visibility.Visible) Assert.False(string.IsNullOrWhiteSpace(item.Content as string));
                        if (retention && page.Retention) Assert.Equal(runs.RetentionText, item.Content);
                    }
                    box.IsDropDownOpen = false;
                }
                if (page.Retention) Assert.Equal(global::SyncShark.Cli.Shared.Api.ActivityFilter.Retention, page.Period());
                page.Boxes[0].SelectedItem = page.Boxes[0].Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, global::SyncShark.Cli.Shared.Api.ActivityFilter.Runs));
                page.Boxes[1].SelectedItem = page.Boxes[1].Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, global::SyncShark.Cli.Shared.Api.ActivityFilter.SevenDays));
                Assert.Equal(global::SyncShark.Cli.Shared.Api.ActivityFilter.Runs, page.Show()); Assert.Equal(global::SyncShark.Cli.Shared.Api.ActivityFilter.SevenDays, page.Period());
            }
            Assert.Equal(items.Count, items.Distinct().Count());
        } finally {
            homeWindow.Close(); runsWindow.Close(); tray.Close();
        }
    });
}
