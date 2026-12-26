using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Pairs page: its cards, its drafts and its replies.</summary>
[Collection(nameof(WpfCollection))]
public sealed class PairsPageTests(WpfTestApp wpf)
{
    /// <summary>A long open pair can be read to its end, also across an update.</summary>
    [Fact]
    public void A_single_expanded_pair_scrolls_to_its_bottom_and_stays_open_on_refresh() => wpf.Run(app =>
    {
        var pair = TestHost.Pair("a", "Pair A", @"C:\A", "/A", "account");
        var host = new ReleasedCommandHost([pair]);
        var external = new RecordingExternalActions();
        var vm = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        var view = new PairsView { DataContext = vm, Height = 220 };
        XamlSmokeTests.Layout(view);
        var list = FindVisualChildren<ListBox>(view).First();
        var scroll = FindVisualChildren<ScrollViewer>(list).First();
        var card = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(vm.SelectedRow));
        double Bottom() => card.TranslatePoint(new Point(0, card.ActualHeight), list).Y;
        Assert.True(Bottom() > list.ActualHeight);
        var trees=FindVisualChildren<TreeView>(card).ToArray();Assert.Equal(2,trees.Length);
        foreach(var tree in trees) {
            scroll.ScrollToTop();view.UpdateLayout();
            tree.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=UIElement.PreviewMouseWheelEvent});
            view.UpdateLayout();Assert.True(scroll.VerticalOffset>0);
        }
        scroll.ScrollToBottom(); view.UpdateLayout();
        Assert.InRange(Bottom(), 0, list.ActualHeight + 1);
        var row=vm.SelectedRow;vm.Draft="FileName:pending.txt";
        host.Call("pair.setPaused",new SetPaused(!pair.Definition.Rules.Paused,pair.Definition.Id)).GetAwaiter().GetResult();
        vm.Refresh(); view.UpdateLayout();
        Assert.Same(row,list.SelectedItem);Assert.Same(card,list.ItemContainerGenerator.ContainerFromItem(row));
        Assert.Equal(!pair.Definition.Rules.Paused,row!.Facts.Definition.Rules.Paused);Assert.Equal("FileName:pending.txt",vm.Draft);
        Assert.True(FindVisualChildren<TabControl>(card).Single().ActualHeight > 0);
        Assert.InRange(Bottom(), 0, list.ActualHeight + 1);
    });

    /// <summary>After Cancel, list, search and page all still show the pair being edited.</summary>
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
            var header = FindVisualChildren<PageHeader>(view).Single();
            ((Button)header.Filters.FindName("Funnel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Drain();
            var search = (TextBox)header.Filters.FindName("SearchField"); var a = shell.PairsPage.Selected!; var b = host.Commands.Pairs.First(row => row.Definition.Name == "Team documents");
            shell.PairsPage.Draft = "FileName:unsaved.txt"; var before = host.Commands.Sends;
            shell.PairsPage.Add.Execute(null); Assert.Equal(a.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            list.SelectedItem = shell.PairsPage.Pairs.Single(r=>r.Facts.Definition.Id==b.Definition.Id); Drain(); Assert.Equal(a.Definition.Id,Assert.IsType<PairRow>(list.SelectedItem).Facts.Definition.Id); Assert.Equal(a.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            search.Text = b.Definition.Name; Drain(); Assert.Empty(search.Text); Assert.Contains(shell.PairsPage.Pairs,r=>r.Facts==a);
            rail.SelectedItem = shell.Navigation[0]; Drain(); Assert.Same(shell.PairsPage, shell.CurrentViewModel); Assert.Same(shell.SelectedNavigation, rail.SelectedItem);
            main.Close(); Assert.True(main.IsVisible); Assert.Equal("FileName:unsaved.txt", shell.PairsPage.Draft); Assert.Equal(before, host.Commands.Sends);
            dialogs.DraftAnswer = DraftChoice.Discard; list.SelectedItem = shell.PairsPage.Pairs.Single(r=>r.Facts.Definition.Id==b.Definition.Id); Drain(); Assert.Equal(b.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            shell.PairsPage.Draft = "FileName:saved.txt"; shell.PairsPage.Save.Execute(null); Drain();
            list.SelectedItem = shell.PairsPage.Pairs.Single(r=>r.Facts.Definition.Id==a.Definition.Id); Drain(); Assert.Equal(a.Definition.Id, shell.PairsPage.Selected?.Definition.Id);
            shell.PairsPage.Selected = b; Drain(); Assert.Equal(b.Definition.Id,Assert.IsType<PairRow>(list.SelectedItem).Facts.Definition.Id); Assert.Equal("FileName:saved.txt", shell.PairsPage.Draft);
        }
        finally { main.Hide(); main.DataContext = null; main.Close(); }
        void Drain() => main.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    });

    /// <summary>A refused change shows its reason on the page.</summary>
    [Fact]
    public void Pairs_shows_refusals_in_the_page() => wpf.Run(app =>
    {
        // Not paused, but stopped by itself: Repair can be pressed and is refused.
        var host = new ReleasedCommandHost([TestHost.Pair("sample", "Documents", @"C:\sample", "/Documents", "account") with { Running = false }]);
        var vm = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), new Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel(host, new RecordingExternalActions()));
        WithView(new PairsView { DataContext = vm }, view =>
        {
            vm.Sync.Execute(null);
            AssertVisibleReply(view, vm.ErrorMessage, "Pair Documents is not syncing.");
            vm.Draft = "invalid rule"; vm.Save.Execute(null);
            AssertVisibleReply(view, vm.ErrorMessage, "must use kind:value");
            vm.PathText = "../outside"; vm.KeepOnPc.Execute(null);
            AssertVisibleReply(view, vm.ErrorMessage, "inside its folder");
            // That rule is still open, so a tick on a folder outside the pair, which would move it, is refused.
            new FolderNode(vm,vm.Selected!.Definition,"local",@"C:\Other","Other",true).Toggle.Execute(null);
            AssertVisibleReply(view, vm.ErrorMessage, ClientText.Get(ClientKey.SaveOrDiscardFirst));
        });
    });

    /// <summary>Both actions use one and the same address.</summary>
    [Fact]
    public void Open_and_copy_target_the_same_escaped_folder_link() => wpf.Run(app =>
    {
        var host = ReviewRegressionTests.Host(); var external = new RecordingExternalActions();
        var editor = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        WithView(new PairsView {DataContext = editor}, view => {
            editor.OpenRemote.Execute(null); editor.CopyRemote.Execute(null);
            Assert.Equal(DropboxFolderLink.Build(editor.Selected!.Definition.RemoteRoot), Assert.Single(external.OpenedLinks));
            Assert.Equal(Assert.Single(external.CopiedTexts), external.OpenedLinks[0]);
        });
    });

    private static void AssertVisibleReply(FrameworkElement view, string? reply, string reason)
    {
        Assert.Contains(reason, reply);
        view.UpdateLayout();
        var line = Assert.IsType<TextBlock>(view.FindName("PageError"));
        Assert.True(line.IsVisible && line.ActualHeight > 0 && line.ActualWidth > 0);
        Assert.Equal(reply, line.Text);
    }
}
