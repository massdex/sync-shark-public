using Massdex.SyncShark.Desktop.Text;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.Views.Dialogs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Runs;
using Massdex.SyncShark.Desktop.Views.Shell;
using Massdex.SyncShark.Desktop.Views.Tray;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Every window and view loads its real XAML and resources, and a real binding reaches a button.</summary>
[Collection(nameof(WpfCollection))]
public sealed class XamlSmokeTests(WpfTestApp wpf)
{
    [Fact]
    public void Workspace_windows_and_bound_pair_and_run_views_load_with_application_resources()
    {
        wpf.Run(application =>
        {
            var host = TestHost.CreateHost();
            var shell = new ShellViewModel(host, new SynchronousDispatcher(),
                new RecordingDialogService(), new RecordingExternalActions(), ReleasedCommandHost.Sample());
            shell.LoadAsync().GetAwaiter().GetResult();

            var main = new MainWindow { DataContext = shell };
            var folderPairs = new PairsView { DataContext = shell.PairsPage };
            shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
            var runs = new RunsView { DataContext = shell.Runs };
            var detail = new RunDetailView { DataContext = shell.Runs.Detail };
            var add = new AddPairWindow
            {
                DataContext = new AddPairViewModel(ReleasedCommandHost.Sample(), new RecordingDialogService()),
            };
            var status = TestHost.ReadStatusAsync(host).GetAwaiter().GetResult();
            var confirm = new ConfirmWindow(new ConfirmRequest("Title", "Message", "Confirm", "Cancel",
                true));
            var tray = new TrayFlyoutWindow { DataContext = shell.Tray };

            Assert.Equal(414, tray.Width);
            Assert.Equal(620, tray.Height);
            var rail = Assert.IsType<ColumnDefinition>(main.FindName("Sidebar"));
            var toggle = Assert.IsType<Button>(main.FindName("RailToggle"));
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(58, rail.Width.Value);
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(196, rail.Width.Value);

            Layout(folderPairs);
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.Add));
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.SyncAll));

            AssertScrollback(host);
            var placementFlyout = new TrayFlyoutWindow { DataContext = shell.Tray };
            placementFlyout.ShowNearCursor(_ => false);
            Assert.False(placementFlyout.IsVisible);
            placementFlyout.ShowNearCursor(_ => true);
            Assert.True(placementFlyout.IsVisible);
            placementFlyout.Close();
            Layout(runs);
            var selector = Assert.Single(FindVisualChildren<ComboBox>(runs));
            shell.Runs.SyncNowCommand.Execute(null);
            Assert.Equal(shell.Runs.SelectedPair!.Name+": "+"Repair completed: 2 marked for sync", shell.Runs.ActionMessage);
            Assert.Same(shell.Runs.SelectedPair, selector.SelectedItem);

            GC.KeepAlive(new object[]
            {
                main, folderPairs, runs, detail, add, confirm, tray,
            });
        });
    }

    [Fact]
    public void Home_selector_and_folder_cards_show_the_account_label() => wpf.Run(_ =>
    {
        var host=TestHost.CreateHost();
        using var shell=new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main=new MainWindow { DataContext=shell, ShowActivated=false, ShowInTaskbar=false };
        try {
            main.Show(); main.UpdateLayout();
            var accounts = Assert.IsType<ComboBox>(main.FindName("AccountPicker"));
            Assert.Equal(string.Empty, accounts.SelectedValue);
            Assert.Contains(shell.AccountOptions, option => option.Key == TestHost.WorkAccountId && option.Value == "Work account");
            var selector=Assert.Single(FindVisualChildren<ComboBox>(main), box => box.Name != "AccountPicker");
            Assert.Equal(TestHost.DesignPairId,Assert.IsType<PairInfo>(selector.SelectedItem).Definition.Id);
            Assert.Contains(FindVisualChildren<TextBlock>(selector),text=>text.Text.Contains("Work account"));
            shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.PairsPage); main.UpdateLayout();
            Assert.Contains(FindVisualChildren<TextBlock>(main),line=>line.DataContext is PairInfo && line.Text=="Work account");
        } finally { main.Hide(); main.DataContext=null; main.Close(); }
    });

    [Fact]
    public void Home_selector_keeps_the_non_first_pair_when_status_replaces_it() => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try {
            main.Show(); main.UpdateLayout();
            var selector = Assert.Single(FindVisualChildren<ComboBox>(main), box => box.Name != "AccountPicker");
            selector.SelectedIndex = 1;
            var choice = Assert.IsType<PairInfo>(selector.SelectedItem);
            Assert.Equal(choice,Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel).Selected);
            const string renamed = "Renamed pair";
            // The command replaces the pair record and signals a real shell status refresh.
            host.Commands.Call("pair.update", new PairUpdate(choice.Definition.Id, Name: renamed)).GetAwaiter().GetResult();
            main.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var selected = Assert.IsType<PairInfo>(selector.SelectedItem);
            Assert.Equal(choice.Definition.Id, selected.Definition.Id);
            Assert.Equal(renamed, selected.Definition.Name);
            Assert.Contains(FindVisualChildren<TextBlock>(selector), text => text.Text == DesktopText.Format("PairAccountFormat",renamed,"Work account"));
        } finally { main.Hide(); main.DataContext = null; main.Close(); }
    });

    [Fact]
    public void Home_and_pair_cards_render_selected_pair_facts_without_global_pause() => wpf.Run(_ =>
    {
        var p = TestHost.Pair("a","A",@"C:\A","/A","account");
        var paused = p with {Definition=p.Definition with {Rules=p.Definition.Rules with {Paused=true}}};
        var problem = TestHost.Pair("b","B",@"C:\B","/B","account");
        problem = problem with {Definition=problem.Definition with {LastError="StoredKey"},ProblemText="Readable problem"};
        var host = new ReleasedCommandHost([paused,problem]);
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>{},_=>{},_=>{});
        var view = new Massdex.SyncShark.Desktop.Views.Home.HomeView {DataContext=home}; Layout(view);
        Assert.Contains(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(view), g=>g.Width==38 && g.IconName=="pause");
        home.Selected=problem; Layout(view);
        Assert.Contains(FindVisualChildren<TextBlock>(view), b=>b.Text==problem.ProblemText);
        var external = new RecordingExternalActions();
        var pairs = new PairsView {DataContext=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external))}; Layout(pairs);
        Assert.Contains(FindVisualChildren<TextBlock>(pairs), b=>Equals(b.DataContext,paused) && b.Text=="Paused");
    });

    [Fact]
    public void Cancelling_a_dirty_selection_keeps_the_real_pair_list_search_and_navigation_in_sync() => wpf.Run(app =>
    {
        var host = new FakeHostClient(); var dialogs = new RecordingDialogService();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow { DataContext = shell, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show(); shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage); main.UpdateLayout();
            var view = FindVisualChildren<PairsView>(main).Single();
            var list = FindVisualChildren<ListBox>(view).First(); var rail = FindVisualChildren<ListBox>(main).First();
            var search = (TextBox)view.FindName("SearchBox"); var a = shell.PairsPage.Selected!; var b = host.Commands.Pairs.First(row => row.Definition.Name == "Team documents");
            shell.PairsPage.Draft = "FileName:unsaved.txt"; var before = host.Commands.Sends;
            shell.PairsPage.Add.Execute(null); Assert.Empty(dialogs.AddPairDialogs);
            list.SelectedItem = b; Drain(); Assert.Equal(a.Definition.Id,Assert.IsType<PairInfo>(list.SelectedItem).Definition.Id); Assert.Equal(a.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            search.Text = b.Definition.Name; Drain(); Assert.Empty(search.Text); Assert.Contains(a, shell.PairsPage.Pairs);
            rail.SelectedItem = shell.Navigation[0]; Drain(); Assert.Same(shell.PairsPage, shell.CurrentViewModel); Assert.Same(shell.SelectedNavigation, rail.SelectedItem);
            main.Close(); Assert.True(main.IsVisible); Assert.Equal("FileName:unsaved.txt", shell.PairsPage.Draft); Assert.Equal(before, host.Commands.Sends);
            dialogs.DraftAnswer = DraftChoice.Discard; list.SelectedItem = b; Drain(); Assert.Equal(b.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            shell.PairsPage.Draft = "FileName:saved.txt"; shell.PairsPage.Save.Execute(null); Drain();
            list.SelectedItem = a; Drain(); Assert.Same(a, shell.PairsPage.Selected);
            shell.PairsPage.Selected = b; Drain(); Assert.Equal(b.Definition.Id,Assert.IsType<PairInfo>(list.SelectedItem).Definition.Id); Assert.Equal("FileName:saved.txt", shell.PairsPage.Draft);
        }
        finally { main.Hide(); main.DataContext = null; main.Close(); }
        void Drain() => main.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    });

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
            var selector = FindVisualChildren<ComboBox>(page).Single();
            var repair = FindVisualChildren<Button>(page).Single(b => b.Command == shell.Runs.SyncNowCommand);
            Assert.True(selector.IsTabStop && repair.IsTabStop && repair.ActualWidth > 0);
            Assert.True(selector.TranslatePoint(new Point(), page).X >= 0);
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
            main.Width = 900; main.UpdateLayout(); Assert.Equal(240, selector.ActualWidth);
        }
        finally { main.Hide(); main.DataContext = null; main.Close(); }
    });

    private static void Layout(FrameworkElement element)
    {
        element.ApplyTemplate();
        element.Measure(new Size(1200, 800));
        element.Arrange(new Rect(0, 0, 1200, 800));
        element.UpdateLayout();
    }

    private static void AssertScrollback(FakeHostClient host)
    {
        var summary = TestHost.DesignAutoSyncSummaryAsync(host).GetAwaiter().GetResult();
        var lines = Enumerable.Range(1, 100)
            .Select(sequence => new RunLine(sequence, "line " + sequence, false))
            .ToArray();
        var proxy = new TestHostProxy(host)
        {
            LinesHook = (_, _, _) => Task.FromResult(TestHost.Lines(lines)),
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);
        viewModel.LoadAsync().GetAwaiter().GetResult();
        var view = new RunDetailView { DataContext = viewModel };
        var window = new Window
        {
            Width = 900,
            Height = 600,
            Content = view,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        var scroll = FindVisualChildren<ScrollViewer>(view).FirstOrDefault();
        Assert.NotNull(scroll);
        scroll!.ScrollToVerticalOffset(20);
        scroll.UpdateLayout();
        var before = scroll.VerticalOffset;
        Assert.True(before > 0, "The test needs a readable scrollback before the live line.");

        host.EmitLiveLineWithSequence(summary.RunId, 101, "live line");
        Assert.Equal("live line", viewModel.Lines[^1].Text);
        window.UpdateLayout();

        Assert.Equal(before, scroll.VerticalOffset);
        window.Close();
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
