using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Views.Connections;
using PickerSource = Massdex.SyncShark.Desktop.Tests.ViewModels.DriveFolderPickerTests.Source;
using K = SyncShark.Core.Contracts.PairActivityKind;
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
        var row=vm.SelectedRow;vm.Draft=IgnoreRule.Parse("FileName:pending.txt");
        host.Call("pair.setPaused",new SetPaused(!pair.Definition.Rules.Paused,pair.Definition.Id)).GetAwaiter().GetResult();
        vm.Refresh(); view.UpdateLayout();
        Assert.Same(row,list.SelectedItem);Assert.Same(card,list.ItemContainerGenerator.ContainerFromItem(row));
        Assert.Equal(!pair.Definition.Rules.Paused,row!.Facts.Definition.Rules.Paused);Assert.Equal(IgnoreRule.Parse("FileName:pending.txt"),vm.Draft);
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
            shell.PairsPage.Draft = IgnoreRule.Parse("FileName:unsaved.txt"); var before = host.Commands.Sends;
            shell.PairsPage.Add.Execute(null); Assert.Equal(a.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            list.SelectedItem = shell.PairsPage.Pairs.Single(r=>r.Facts.Definition.Id==b.Definition.Id); Drain(); Assert.Equal(a.Definition.Id,Assert.IsType<PairRow>(list.SelectedItem).Facts.Definition.Id); Assert.Equal(a.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            search.Text = b.Definition.Name; Drain(); Assert.Empty(search.Text); Assert.Contains(shell.PairsPage.Pairs,r=>r.Facts==a);
            rail.SelectedItem = shell.Navigation[0]; Drain(); Assert.Same(shell.PairsPage, shell.CurrentViewModel); Assert.Same(shell.SelectedNavigation, rail.SelectedItem);
            main.Close(); Assert.True(main.IsVisible); Assert.Equal(IgnoreRule.Parse("FileName:unsaved.txt"), shell.PairsPage.Draft); Assert.Equal(before, host.Commands.Sends);
            dialogs.DraftAnswer = DraftChoice.Discard; list.SelectedItem = shell.PairsPage.Pairs.Single(r=>r.Facts.Definition.Id==b.Definition.Id); Drain(); Assert.Equal(b.Definition.Id,shell.PairsPage.Selected?.Definition.Id);
            shell.PairsPage.Draft = IgnoreRule.Parse("FileName:saved.txt"); shell.PairsPage.Save.Execute(null); Drain();
            list.SelectedItem = shell.PairsPage.Pairs.Single(r=>r.Facts.Definition.Id==a.Definition.Id); Drain(); Assert.Equal(a.Definition.Id, shell.PairsPage.Selected?.Definition.Id);
            shell.PairsPage.Selected = b; Drain(); Assert.Equal(b.Definition.Id,Assert.IsType<PairRow>(list.SelectedItem).Facts.Definition.Id); Assert.Equal(IgnoreRule.Parse("FileName:saved.txt"), shell.PairsPage.Draft);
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
            vm.RuleInput = "a:b";
            vm.Save.Execute(null);
            AssertVisibleReply(view, vm.ErrorMessage, "Don't include a path or wildcards");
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

    /// <summary>The card and its menu name the service of the saved pair; only a Dropbox pair has a Dropbox address to open or copy.</summary>
    [Theory, InlineData("Light", true), InlineData("Dark", true), InlineData("Light", false), InlineData("Dark", false)]
    public void A_card_and_its_menu_name_the_service_of_the_pair(string theme, bool drive) => wpf.Run(theme, app =>
    {
        var pair = ServicePair(drive);
        var vm = PageOf(pair);
        Assert.True(vm.SelectAsync(null).IsCompletedSuccessfully);
        WithView(new PairsView { DataContext = vm, Background = (System.Windows.Media.Brush)app.FindResource("Canvas") }, view =>
        {
            Picture(view, $"Pairs-{ServiceWord(drive)}-{theme}.png");
            var header = FindVisualChildren<ContentControl>(view).Single(c => c.Name == "Header");
            var glyphs = FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(header).Select(g => g.IconName).ToArray();
            var words = string.Join("\n", FindVisualChildren<TextBlock>(header).Select(t => t.Text));
            var shown = Visibility.Hidden;
            var button = Buttons(view).Single(b => Equals(b.DataContext, pair) && b.ContextMenu != null);
            var menu = RightClick(button);
            try
            {
                menu.UpdateLayout();
                Picture(menu, $"PairMenu-{ServiceWord(drive)}-{theme}.png");
                shown = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, ClientText.Get(ClientKey.Dropbox))).Visibility;
            }
            finally { menu.IsOpen = false; }
            Assert.Multiple(
                () => Assert.Equal(drive ? Visibility.Collapsed : Visibility.Visible, shown),
                () => Assert.Contains(drive ? "Account A: Google Drive" : "Account A: /Folder A", words),
                () => Assert.Contains(drive ? "cloud" : "dropbox", glyphs),
                () => Assert.DoesNotContain(drive ? "dropbox" : "cloud", glyphs));
        });
    });

    /// <summary>The chooser in Accounts shows the actual listing and explains that its choice is temporary.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Drive_chooser_in_Settings_only_reports_the_choice(string theme) => wpf.Run(theme, app =>
    {
        var source = new ViewModels.DriveFolderPickerTests.Source { Accounts = [ViewModels.DriveFolderPickerTests.Drive("one")], Pages = [[new("Plans", true, Id: "folder-a"), new("Plans", true, Id: "folder-c")]] };
        var accounts = new ConnectionsViewModel(source, new RecordingExternalActions());
        Assert.True(accounts.LoadAccounts().IsCompletedSuccessfully);
        Assert.True(accounts.Browse.ExecuteAsync("one").IsCompletedSuccessfully);
        WithView(new Massdex.SyncShark.Desktop.Views.Connections.ConnectionsView { DataContext = accounts, Background = (System.Windows.Media.Brush)app.FindResource("Canvas") }, view =>
        {
            var picker = Assert.Single(accounts.VisibleRows).Picker!;
            Assert.Single(source.Reads);
            Assert.Contains(FindVisualChildren<TextBlock>(view), text => text.IsVisible && text.Text == "Plans");
            Buttons(view).Single(button => button.Command == picker.Choose).Command.Execute(null);
            Picture(view, $"Accounts-{theme}.png");
            Assert.Contains(FindVisualChildren<TextBlock>(view), text => text.IsVisible && text.Text == ClientText.Format(ClientKey.ChosenFolder, "My Drive", "root"));
            Assert.Single(FindVisualChildren<UserControl>(view), control => control.IsVisible && control.DataContext == picker);
        });
    });

    private static PickerSource OfferedDrive(params PairInfo[] pairs) => new(pairs)
    {
        RootId = "drive-id",
        Accounts = [ViewModels.DriveFolderPickerTests.Drive("one") with { Pairs = true }, new("files", "Files")],
        Pages = [[new("Plans", true, Id: "folder-a"), new("Photos", true, Id: "folder-b")]]
    };

    private static void WithDraft(PickerSource source, Action<PairsViewModel, UserControl> check)
    {
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(source, new RecordingDialogService());
        Assert.True(page.Add.ExecuteAsync().IsCompletedSuccessfully);
        WithView(new PairEditor { DataContext = page }, editor => check(page, editor));
    }

    private static DriveFolderPicker ShownPicker(UserControl editor)
    {
        editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        return Assert.IsType<DriveFolderPicker>(Assert.Single(FindVisualChildren<DriveFolderChooser>(editor), view => view.IsVisible).DataContext);
    }

    /// <summary>The editor reads the selected account, takes a folder by ID and can replace it with My Drive.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Drive_chooser_in_the_editor_sets_only_the_draft(string theme) => wpf.Run(theme, app =>
    {
        var source = OfferedDrive();
        WithDraft(source, (page, editor) =>
        {
            var dropbox = Assert.Single(page.Folders.RemoteTree);
            dropbox.Expanded = true;
            Assert.Equal(["Photos", "Plans"], dropbox.Nodes.Select(node => node!.Name));
            Picture(editor, $"Dropbox-{theme}.png");
            var held = new TaskCompletionSource<ApiResult>();
            source.Terminal = held.Task;
            ((ComboBox)editor.FindName("PairAccount")).SelectedValue = "one";
            var picker = ShownPicker(editor);
            Assert.False(picker.Choose.CanExecute(null));
            Assert.Null(page.Editing!.RemoteRootId);
            Assert.Contains(FindVisualChildren<Control>(editor), control => control.IsVisible && control.Template == app.FindResource("LoadingRows"));
            Picture(editor, $"Loading-{theme}.png");
            Assert.False(ToolTipService.GetIsEnabled(FindVisualChildren<TextBlock>(editor).Single(text => text.IsVisible && text.Text == picker.Current.Name)));
            source.Terminal = null;
            held.SetResult(PickerSource.Success("drive-id"));
            Assert.Same(picker, ShownPicker(editor));
            Assert.Equal(new FolderChildren(null, null, "", true, "one", ParentId: ""), source.Reads.Last().Request);
            Picture(editor, $"Folders-{theme}.png");
            source.Pages = [];

            var list = Assert.Single(FindVisualChildren<ListBox>(editor), box => box.DataContext == picker);
            list.SelectedItem = list.Items.Cast<FolderChild>().Single(row => row.Name == "Plans");
            Assert.True(picker.Open.ExecuteAsync().IsCompletedSuccessfully);
            Assert.Equal("folder-a", source.Reads.Last().Request.ParentId);
            Picture(editor, $"BeforeChoice-{theme}.png");
            Buttons(editor).Single(button => button.Command == picker.Choose).Command.Execute(null);
            var root = Assert.Single(page.Folders.RemoteTree);
            Assert.Equal(("folder-a", "Plans"), (page.Editing.RemoteRootId, root.Name));
            root.Expanded = true;
            Assert.Equal("Schedule.txt", Assert.Single(root.Nodes)!.Name);
            Picture(editor, $"Chosen-{theme}.png");
            Assert.DoesNotContain(FindVisualChildren<DriveFolderChooser>(editor), chooser => chooser.IsVisible);
            Buttons(editor).Single(button => Equals(button.ToolTip, page.Folders.BrowserLabel)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var again = ShownPicker(editor);
            Assert.True(again.Choose.ExecuteAsync().IsCompletedSuccessfully);
            Assert.Equal("My Drive", Assert.Single(page.Folders.RemoteTree).Name);
            Assert.Equal("drive-id", page.Editing.RemoteRootId);
            Assert.Null(again.Status);
            Assert.Empty(source.Pairs);
        });
    });

    /// <summary>Folders of one name differ for a screen reader, no line shows an ID, and Enter or a double click opens a row.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Drive_chooser_shows_names_and_opens_its_rows(string theme) => wpf.Run(theme, app =>
    {
        var source = OfferedDrive();
        source.Pages = [[new("Plans", true, Id: "folder-a"), new("Photos", true, Id: "folder-b"), new("Plans", true, Id: "folder-c")]];
        WithDraft(source, (page, editor) =>
        {
            page.Account = "one";
            var picker = ShownPicker(editor);
            var chooser = Assert.Single(FindVisualChildren<DriveFolderChooser>(editor), view => view.IsVisible);
            var list = Assert.Single(FindVisualChildren<ListBox>(chooser));
            var buttons = Buttons(chooser).ToArray();
            Picture(editor, $"Twins-{theme}.png");
            editor.HorizontalAlignment = HorizontalAlignment.Left;
            editor.Width = NarrowestEditor(editor);
            editor.UpdateLayout();
            Picture(editor, $"TwinsNarrow-{theme}.png");
            Assert.All(buttons, button => Assert.InRange(button.TranslatePoint(new Point(button.ActualWidth, 0), chooser).X, 1, chooser.ActualWidth));
            Assert.Multiple(
                () => Assert.Equal("Plans (folder-a)", System.Windows.Automation.AutomationProperties.GetName(Row("folder-a"))),
                () => Assert.Equal("Plans (folder-c)", System.Windows.Automation.AutomationProperties.GetName(Row("folder-c"))),
                () => Assert.Equal("Plans (folder-c)", Row("folder-c").ToolTip),
                () => Assert.DoesNotContain(FindVisualChildren<TextBlock>(chooser), text => text.IsVisible && (text.Text.Contains("folder-") || text.Text.Contains("drive-id"))),
                () => Assert.Equal(["back", "next", "sync", "check", "close"], buttons.SelectMany(button => FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(button)).Select(glyph => glyph.IconName)),
                () => Assert.Equal(["Back", "Open", "Refresh", "Choose", "Cancel"], buttons.Select(System.Windows.Automation.AutomationProperties.GetName)));

            Row("folder-a").IsSelected = true;
            var reads = source.Reads.Count;
            DoubleClick(list);
            Assert.Equal(reads, source.Reads.Count);
            // The test window is not active: it takes a focus only while it holds none.
            System.Windows.Input.FocusManager.SetFocusedElement(System.Windows.Input.FocusManager.GetFocusScope(list), null);
            DoubleClick(Row("folder-a"));
            Assert.Equal("folder-a", source.Reads.Last().Request.ParentId);
            Assert.Same(picker, ShownPicker(editor));
            Assert.Contains(FindVisualChildren<TextBlock>(chooser), text => text.Text == "Plans" && Equals(text.ToolTip, "folder-a") && ToolTipService.GetIsEnabled(text));
            Assert.True(buttons.Single(button => button.Command == picker.Refresh).IsFocused);

            var row = Row("folder-c");
            row.IsSelected = true;
            row.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(row)!, Environment.TickCount, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
            Assert.Equal("folder-c", source.Reads.Last().Request.ParentId);

            ListBoxItem Row(string id) => Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(list.Items.Cast<FolderChild>().Single(folder => folder.Id == id)));
            void DoubleClick(object source) => list.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent, Source = source });
        });
    });

    // The window at its smallest, less its open menu, the page and the card around the editor.
    private static double NarrowestEditor(FrameworkElement editor)
    {
        var page = (Thickness)editor.FindResource("PageMargin");
        var card = (Thickness)editor.FindResource("PairCardPadding");
        return (double)editor.FindResource("ShellMinWidth") - ((GridLength)editor.FindResource("ExpandedRailColumn")).Value - page.Left - page.Right - card.Left - card.Right;
    }

    /// <summary>An incomplete listing and a late answer after a change never supply a folder for the pair.</summary>
    [Theory, InlineData(ApiResult.Failed, true), InlineData(ApiResult.Partial, false)]
    public void Drive_chooser_drops_failed_and_cancelled_lists(string status, bool discard) => wpf.Run(_ =>
    {
        var source = OfferedDrive();
        source.Terminal = Task.FromResult(new ApiResult(status));
        WithDraft(source, (page, editor) =>
        {
            page.Account = "one";
            var picker = ShownPicker(editor);
            Assert.Empty(picker.Rows);
            Assert.False(picker.Choose.CanExecute(null));
            Assert.NotEmpty(picker.Status!);
            var held = new TaskCompletionSource<ApiResult>();
            source.Terminal = held.Task;
            var pending = picker.Refresh.ExecuteAsync();
            var token = source.Reads.Last().Token;
            if (discard) page.Discard.Execute(null);
            else page.Account = "files";
            Assert.True(token.IsCancellationRequested);
            held.SetResult(PickerSource.Success("late"));
            editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(pending.IsCompletedSuccessfully);
            Assert.False(picker.Choose.CanExecute(null));
            Assert.Null(page.Editing?.RemoteRootId);
            if (discard) Assert.Null(page.Editing);
            else Assert.Equal("/", Assert.Single(page.Folders.RemoteTree).Name);
        });
    });

    /// <summary>A saved pair can choose another folder, cancel the choice, or leave while the list is loading.</summary>
    [Fact]
    public void Drive_chooser_closes_when_a_synced_pair_is_left() => wpf.Run(_ =>
    {
        var saved = ServicePair(true);
        var source = OfferedDrive(saved with { Definition = saved.Definition with { ConnectionId = "one", Rules = saved.Definition.Rules with { FirstSynced = true } } });
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(source, new RecordingDialogService());
        Assert.True(page.Accounts.LoadAccounts().IsCompletedSuccessfully);
        WithView(new PairEditor { DataContext = page }, editor =>
        {
            var change = Buttons(editor).Single(button => Equals(button.ToolTip, page.Folders.BrowserLabel));
            Assert.False(Assert.IsType<ScrollViewer>(editor.FindName("DriveChooser")).IsVisible);
            Assert.DoesNotContain(FindVisualChildren<DriveFolderChooser>(editor), chooser => chooser.IsVisible);
            change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ShownPicker(editor).Choose.Execute(null);
            Assert.Equal("drive-id", page.Editing!.RemoteRootId);
            page.Discard.Execute(null);
            Assert.Equal("folder-id", page.Editing.RemoteRootId);
            change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ShownPicker(editor).Close.Execute(null);
            Assert.Equal("folder-id", page.Editing.RemoteRootId);
            var held = new TaskCompletionSource<ApiResult>();
            source.Terminal = held.Task;
            change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var picker = ShownPicker(editor);
            Assert.True(page.ResolveDraft().IsCompletedSuccessfully);
            Assert.True(source.Reads.Last().Token.IsCancellationRequested);
            held.SetResult(PickerSource.Success("late"));
            Assert.False(picker.Choose.CanExecute(null));
            Assert.Equal("folder-id", page.Editing.RemoteRootId);
        });
    });

    private static PairInfo SavedDrive(string id, string folder)
    {
        var pair = ServicePair(true);
        return pair with { Definition = pair.Definition with { Id = id, ConnectionId = "one", RemoteRootId = folder } };
    }

    private static ApiResult Told(string id, string name) => new(ApiResult.Ok, new FolderCursor(null, ParentId: id, ParentName: name));

    /// <summary>A saved pair shows the name of its Drive folder without a choice; what is open and ticked in the tree stays when the name arrives.</summary>
    [Fact]
    public void A_saved_Drive_pair_shows_the_name_that_Google_tells() => wpf.Run(_ =>
    {
        var source = OfferedDrive(SavedDrive("a", "folder-id"));
        var held = new TaskCompletionSource<ApiResult>();
        source.Terminal = held.Task;
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(source, dialogs);
        Assert.Equal(new FolderChildren(null, null, "", true, "one", ParentId: "folder-id"), Assert.Single(source.Reads).Request);
        WithView(new PairEditor { DataContext = page }, editor =>
        {
            var root = Assert.Single(page.Folders.RemoteTree);
            Assert.Equal(ClientText.Get(ClientKey.GoogleDrive), root.Name);
            root.Expanded = true;
            var row = Assert.Single(root.Nodes)!;
            row.Toggle.Execute(null);
            Assert.False(row.Included);
            held.SetResult(Told("folder-id", "Plans"));
            Idle(editor);
            Assert.Equal("Plans", root.Name);
            Assert.Contains(FindVisualChildren<TextBlock>(editor), text => text.IsVisible && text.Text == "Plans");
            Assert.Same(root, Assert.Single(page.Folders.RemoteTree));
            Assert.True(root.Expanded);
            Assert.Same(row, Assert.Single(root.Nodes));
            Assert.False(row.Included);
            page.ResetRoots.Execute(null);
            Assert.Contains("Plans (folder-id)", dialogs.Confirmations.Last().Message);
        });
    });

    /// <summary>The name closes no open chooser, and a late one changes nothing for another pair or another folder.</summary>
    [Theory, InlineData("chooser"), InlineData("pair"), InlineData("folder")]
    public void A_late_folder_name_changes_nothing_else(string way) => wpf.Run(_ =>
    {
        var source = OfferedDrive(SavedDrive("a", "folder-id"), SavedDrive("b", "folder-b"));
        var held = new TaskCompletionSource<ApiResult>();
        source.Terminal = held.Task;
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(source, new RecordingDialogService());
        source.Terminal = way == "pair" ? Task.FromResult(Told("folder-b", "Bills")) : null;
        if (way == "chooser") page.Folders.BrowseDrive();
        if (way == "pair") page.SelectPair("b");
        if (way == "folder") Assert.True(page.Folders.ChooseDriveFolder("one", "folder-c", "Bills"));
        var (picker, open, choices) = (page.Folders.Picker, page.Editing, page.EditorChoices);
        Assert.Equal(way == "chooser", picker != null);
        held.SetResult(Told("folder-id", "Plans"));
        Idle(Application.Current);
        var expected = way == "chooser" ? "Plans" : "Bills";
        Assert.Equal(expected, Assert.Single(page.Folders.RemoteTree).Name);
        Assert.Equal(expected, page.Folders.RemoteName(page.Editing!));
        Assert.Same(picker, page.Folders.Picker);
        Assert.Same(open, page.Editing);
        Assert.Same(choices, page.EditorChoices);
    });

    /// <summary>A failed read leaves the name of the service, without a message or another try.</summary>
    [Fact]
    public void A_failed_folder_name_leaves_the_name_of_the_service() => wpf.Run(_ =>
    {
        var source = OfferedDrive(SavedDrive("a", "folder-id"));
        source.Terminal = Task.FromResult(new ApiResult(ApiResult.Failed, new FolderCursor(null, ParentId: "folder-id", ParentName: "Plans")));
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(source, new RecordingDialogService());
        Idle(Application.Current);
        Assert.Equal(ClientText.Get(ClientKey.GoogleDrive), Assert.Single(page.Folders.RemoteTree).Name);
        Assert.Single(source.Reads);
        Assert.False(page.HasError);
    });

    // The page of saved Drive pairs whose first one still waits for the name of its folder.
    private static (PickerSource Source, TaskCompletionSource<ApiResult> Held, PairsViewModel Page) WaitingForName(params PairInfo[] pairs)
    {
        var held = new TaskCompletionSource<ApiResult>();
        var source = OfferedDrive(pairs);
        source.Terminal = held.Task;
        return (source, held, ViewModels.FolderPairs.PairsViewModelTests.Page(source, new RecordingDialogService()));
    }

    /// <summary>A filter typed before the name comes shows what the name makes true, whether it matches then or no longer does.</summary>
    [Theory, InlineData("Plans", true), InlineData("Google", false)]
    public void A_filter_follows_the_name_that_Google_tells(string search, bool found) => wpf.Run(_ =>
    {
        var (source, held, page) = WaitingForName(SavedDrive("a", "folder-id"));
        var browser = page.Folders.Browser!;
        browser.Search = search;
        Assert.Equal(found ? 0 : 1, browser.Roots.Length);
        Assert.False(browser.Loading);
        Assert.Equal(found, browser.Empty != null);
        held.SetResult(Told("folder-id", "Plans"));
        Idle(Application.Current);
        Assert.Equal("Plans", Assert.Single(page.Folders.RemoteTree).Name);
        Assert.Equal(found ? page.Folders.RemoteTree : [], browser.Roots);
        Assert.Equal(!found, browser.Empty != null);
        Assert.Single(source.Reads);
    });

    /// <summary>The read of a folder's name ends when its pair is left, so going to another pair and back leaves one.</summary>
    [Fact]
    public void Leaving_a_pair_ends_the_read_of_its_folder_name() => wpf.Run(_ =>
    {
        var (source, held, page) = WaitingForName(SavedDrive("a", "folder-id"), SavedDrive("b", "folder-b"));
        page.SelectPair("b");
        page.SelectPair("a");
        Assert.Equal(["folder-id", "folder-b", "folder-id"], source.Reads.Select(read => read.Request.ParentId));
        Assert.Equal([true, true, false], source.Reads.Select(read => read.Token.IsCancellationRequested));
        held.SetResult(Told("folder-id", "Plans"));
        Idle(Application.Current);
        Assert.Equal("Plans", Assert.Single(page.Folders.RemoteTree).Name);
        Assert.False(page.HasError);
    });

    /// <summary>Discard on a saved pair closes the chooser also while its list still loads.</summary>
    [Fact]
    public void Discard_closes_the_chooser_of_a_saved_pair_while_its_list_loads() => wpf.Run(_ =>
    {
        var source = OfferedDrive(SavedDrive("a", "folder-id"));
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(source, new RecordingDialogService());
        var held = new TaskCompletionSource<ApiResult>();
        source.Terminal = held.Task;
        page.Folders.BrowseDrive();
        var picker = page.Folders.Picker!;
        page.Discard.Execute(null);
        Assert.False(page.Folders.Choosing);
        Assert.True(source.Reads.Last().Token.IsCancellationRequested);
        held.SetResult(PickerSource.Success("late"));
        Idle(Application.Current);
        Assert.False(picker.Choose.CanExecute(null));
        Assert.Equal("folder-id", page.Editing!.RemoteRootId);
    });

    private static void Idle(System.Windows.Threading.DispatcherObject shown) => shown.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    /// <summary>The open editor and its larger window name the pair's service, and only a Dropbox pair has choices about online-only files.</summary>
    [Theory, InlineData("Light", true), InlineData("Dark", true), InlineData("Light", false), InlineData("Dark", false)]
    public void The_editor_names_the_service_of_the_pair(string theme, bool drive) => wpf.Run(theme, app =>
    {
        var vm = PageOf(ServicePair(drive));
        WithView(new Massdex.SyncShark.Desktop.Views.FolderPairs.PairEditor { DataContext = vm }, editor =>
        {
            var root = Assert.Single(vm.Folders.RemoteTree);
            root.Expanded = true;
            Picture(editor, $"Editor-{ServiceWord(drive)}-{theme}.png");
            var words = FindVisualChildren<TextBlock>(editor).Where(text => text.IsVisible).Select(text => text.Text).ToArray();
            var storage = FindVisualChildren<TabItem>(editor).Single(tab => Equals(tab.Header, ClientText.Get(ClientKey.PairStorage)));
            var window = new Massdex.SyncShark.Desktop.Views.FolderPairs.DropboxFolderBrowserWindow(vm);
            var panel = (FrameworkElement)window.Content;
            XamlSmokeTests.Layout(panel);
            var titles = FindVisualChildren<TextBlock>(panel).Select(text => text.Text).ToArray();
            window.Close();
            FindVisualChildren<TabItem>(editor).Single(tab => Equals(tab.Header, ClientText.Get(ClientKey.SettingsPage))).IsSelected = true;
            Picture(editor, $"PairSettings-{ServiceWord(drive)}-{theme}.png");
            editor.UpdateLayout();
            var rename = FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.SettingRow>(editor).Single(row => row.Title == ClientText.Get(ClientKey.PairFixWindowsNames));
            Assert.Multiple(
                () => Assert.Equal(!drive, rename.IsVisible),
                () => Assert.Contains(ClientText.Get(drive ? ClientKey.GoogleDrive : ClientKey.Dropbox), words),
                () => Assert.Equal(!drive, words.Contains(ClientText.Get(ClientKey.Dropbox))),
                () => Assert.Equal(drive ? Visibility.Collapsed : Visibility.Visible, storage.Visibility),
                () => Assert.Contains(ClientText.Get(drive ? ClientKey.ChooseDriveFolder : ClientKey.DropboxFolderBrowserTitle), titles));
        });
    });

    /// <summary>Cancel in the focused tree puts back the original folder and its first-sync answers together.</summary>
    [Fact]
    public void Cancelling_the_focused_tree_restores_the_original_choices() => wpf.Run(_ =>
    {
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(new ReleasedCommandHost([ServicePair(false)]), new RecordingDialogService());
        var root = Assert.Single(page.Folders.RemoteTree);
        root.Load.ExecuteAsync().GetAwaiter().GetResult();
        var children = root.Nodes.OfType<FolderNode>().Where(n => !n.IsFile).ToArray();
        page.Folders.PickRoot("remote", children.First().Address);
        var choices = page.EditorChoices;
        choices.OneSide = choices.OneSideOptions.Single(option => option.Value == FolderStateChange.Match);
        var window = new DropboxFolderBrowserWindow(page) { ShowActivated = false };
        window.ContentRendered += (_, _) =>
        {
            try
            {
                var box = FindVisualChildren<CheckBox>(window).Single(b => b.DataContext == children.Last());
                box.Command.Execute(box.CommandParameter);
                Assert.NotSame(choices, page.EditorChoices);
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(window.Footer.CancelButton);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            }
            catch
            {
                window.Close();
                throw;
            }
        };
        Assert.False(window.ShowDialog());
        Assert.Equal(children.First().Address, page.Editing!.RemoteRoot);
        Assert.Same(choices, page.EditorChoices);
        Assert.Equal(FolderStateChange.Match, choices.OneSide.Value);
    });

    /// <summary>When Storage is no longer available the editor opens Folders, not a hidden tab.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Storage_yields_to_Folders_when_the_pair_changes_service(string theme) => wpf.Run(theme, app =>
    {
        var vm = PageOf(ServicePair(false));
        WithView(new Massdex.SyncShark.Desktop.Views.FolderPairs.PairEditor { DataContext = vm }, editor =>
        {
            var tabs = Assert.Single(FindVisualChildren<TabControl>(editor));
            var storage = tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, ClientText.Get(ClientKey.PairStorage)));
            storage.IsSelected = true;
            editor.UpdateLayout();
            Assert.True(storage.IsSelected);
            editor.DataContext = PageOf(ServicePair(true));
            editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Picture(editor, $"Storage-{theme}.png");
            editor.UpdateLayout();
            Assert.Same(tabs.Items[0], tabs.SelectedItem);
            Assert.False(storage.IsVisible);
        });
    });

    /// <summary>Add opens a card with the device icon instead of a fault.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Adding_a_pair_shows_no_fault(string theme) => wpf.Run(theme, app =>
    {
        var page = TestHost.Editor(new ReleasedCommandHost([]), new RecordingDialogService());
        Assert.True(page.Add.ExecuteAsync().IsCompletedSuccessfully);
        WithView(new PairsView { DataContext = page, Background = (System.Windows.Media.Brush)app.FindResource("Canvas") }, view =>
        {
            Picture(view, $"DraftPair-{theme}.png");
            var header = FindVisualChildren<ContentControl>(view).Single(c => c.Name == "Header");
            Assert.False(FindVisualChildren<ContentPresenter>(header).Single(p => p.Name == "RunMark").IsVisible);
            Assert.DoesNotContain(FindVisualChildren<TextBlock>(header), t => t.Text == ClientText.Get(ClientKey.Unavailable));
        });
    });

    /// <summary>The open page follows light wakes without reopening the editor or losing the rename.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Pair_activity_follows_the_host_without_a_status_read(string theme) => wpf.Run(theme, app =>
    {
        var pair = ServicePair(false) with { Phase = "Acting", Activity = new(K.Upload) };
        var other = TestHost.Pair("b", "Pair B", @"C:\B", "/B", "account") with { Phase = "Acting", Activity = new(K.Upload) };
        using var live = new LiveHost(hostPipe: Guid.NewGuid().ToString());
        var reader = new TestHostProxy(TestHost.CreateHost());
        var peer = ViewModels.HomeRefreshTests.Peer;
        reader.StatusHook = _ => Task.FromResult(new StatusRead(ApiResult.Success, peer, live.ReadPairs([pair, other])));
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), live);
        Assert.True(shell.RefreshAsync().IsCompletedSuccessfully);
        var page = shell.PairsPage;
        Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        WithView(new PairsView { DataContext = page, Background = (System.Windows.Media.Brush)app.FindResource("Canvas") }, view =>
        {
            var first = page.Pairs.First();
            var second = page.Pairs.Last();
            var header = FindVisualChildren<ContentControl>(view).Single(c => c.Name == "Header" && Equals(c.DataContext, first.Facts));
            void Show(K kind)
            {
                var wake = new Wake(live.Consumed + 1, null, false) { LivePairs = new() {
                    ["a"] = new("Acting", true, new(kind)), ["b"] = new("Acting", true, other.Activity) } };
                Assert.True(live.TakeWake(reader, wake, peer.Generation, CancellationToken.None).IsCompletedSuccessfully);
                if (kind == K.WaitForDropbox) shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == page);
                Assert.Same(page, shell.CurrentViewModel);
                view.UpdateLayout();
                if (kind == K.WaitForDropbox) Picture(view, $"PairActivity-{theme}.png");
                Assert.Equal(kind, live.Pairs.First().Activity!.Kind);
                Assert.Contains(FindVisualChildren<TextBlock>(header), t => t.IsVisible && t.Text == PairStateMapper.Word(live.Pairs.First()));
            }
            Show(K.WaitForDropbox);
            page.SelectedRow = second;
            page.Draft = IgnoreRule.Parse("FileName:pending.txt");
            IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FileExtension, ".bak"));
            page.BeginRename.Execute(second.Facts);
            page.NameDraft = "Typed name";
            Show(K.Upload);
            Assert.Same(second, page.SelectedRow);
            Assert.True(second.IsRenaming);
            Assert.Equal("Typed name", page.NameDraft);
            Assert.Equal(IgnoreRule.Parse("FileName:pending.txt"), page.Draft);
            Assert.Equal((IgnoreRule.KindName.FileExtension, ".bak"), (page.RuleKind, page.RuleInput));
        });
    });

    /// <summary>Every pair shows the computer sign and its word, and a local title renames its pair.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Every_pair_shows_the_computer_sign_and_word_and_a_local_title_renames_it(string theme) => wpf.Run(theme, app =>
    {
        var first = ServicePair(false);
        var idle = first with { Definition = first.Definition with { Rules = first.Definition.Rules with { FirstSyncs = [] } } };
        var paused = TestHost.Pair("b", "Pair B", @"C:\Pair B", "/Folder B", "account");
        var syncing = TestHost.Pair("c", "Pair C", @"C:\Pair C", "/Folder C", "account");
        var stopped = TestHost.Pair("d", "Pair D", @"C:\Pair D", "/Folder D", "account");
        var host = new ReleasedCommandHost([
            idle,
            paused with { Running = false, Definition = paused.Definition with { Rules = paused.Definition.Rules with { Paused = true } } },
            syncing with { Phase = "Acting" },
            stopped with { Running = false, ProblemText = "Stopped" }]);
        var vm = TestHost.Editor(host, new RecordingDialogService());
        Assert.True(vm.SelectAsync(null).IsCompletedSuccessfully);
        WithView(new PairsView { DataContext = vm, Background = (System.Windows.Media.Brush)app.FindResource("Canvas") }, view =>
        {
            Picture(view, $"PairStates-{theme}.png");
            var headers = FindVisualChildren<ContentControl>(view).Where(c => c.Name == "Header").ToArray();
            Assert.Equal(host.Pairs.Count, headers.Length);
            foreach (var header in headers)
            {
                var pair = Assert.IsType<PairInfo>(header.DataContext);
                AssertComputerSignAndWord(header, PairStateMapper.Word(pair));
            }
            var title = FindVisualChildren<TextBlock>(headers.Last()).Single(t => t.Name == "PathTitle");
            var link = Assert.IsType<System.Windows.Documents.Hyperlink>(title.Inlines.Single());
            link.Command!.Execute(null);
            Assert.True(vm.Pairs.Last().IsRenaming);
        });
        var device = new DeviceHost();
        var choice = new DeviceChoice(new SynchronousDispatcher(), device)
        {
            Account = () => string.Empty,
            AccountNames = () => new Dictionary<string, string> { [DeviceHost.Account] = "Account A" },
            Usable = () => true,
            Picked = () => Task.CompletedTask,
            Arrived = () => { },
        };
        try
        {
            choice.IsOpen = true;
            choice.IsOpen = false;
            choice.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
            choice.Follow(DateTime.Now);
            var report = new DevicePair(DeviceHost.PairId, "Papers", "/", false, false, 0, []);
            device.ReportedAt = DateTimeOffset.Now;
            device.Arrive(DeviceHost.Laptop, DateTimeOffset.Now, report).GetAwaiter().GetResult();
            var away = new PairsViewModel(new AccountHost(device, () => DeviceHost.Account, choice), new RecordingDialogService(), new RecordingExternalActions(), new ConnectionsViewModel(device, new RecordingExternalActions())) { Devices = choice };
            away.Refresh();
            WithView(new PairsView { DataContext = away, Background = (System.Windows.Media.Brush)app.FindResource("Canvas") }, view =>
            {
                Picture(view, $"PairStatesAway-{theme}.png");
                var header = Assert.Single(FindVisualChildren<ContentControl>(view), c => c.Name == "Header");
                var pair = Assert.IsType<PairInfo>(header.DataContext);
                AssertComputerSignAndWord(header, OtherDevices.StateText(PairStateMapper.Map([pair]), pair));
            });
        }
        finally { choice.Dispose(); }
    });

    private static void AssertComputerSignAndWord(ContentControl header, string word)
    {
        var computer = FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(header).Single(g => g.Name == "ItemIcon");
        var mark = FindVisualChildren<ContentPresenter>(header).Single(p => p.Name == "RunMark");
        Assert.Multiple(
            () => Assert.True(computer.IsVisible),
            () => Assert.Equal(Massdex.SyncShark.Desktop.Presentation.CommandGlyph.Device, computer.IconName),
            () => Assert.False(mark.IsVisible),
            () => Assert.Contains(FindVisualChildren<TextBlock>(header), t => t.IsVisible && t.Text == word));
    }

    private static PairsViewModel PageOf(PairInfo pair)
    {
        var host = new NamedAccountHost(new([pair]));
        var external = new RecordingExternalActions();
        var accounts = new ConnectionsViewModel(host, external);
        Assert.True(accounts.LoadAccounts().IsCompletedSuccessfully);
        return new PairsViewModel(host, new RecordingDialogService(), external, accounts);
    }

    /// <summary>A saved pair with Google Drive, which holds a folder ID and no folder name, or the same pair with Dropbox.</summary>
    internal static PairInfo ServicePair(bool drive)
    {
        var pair = TestHost.Pair("a", "Pair A", @"C:\Pair A", "/Folder A", "account");
        return drive ? pair with { Definition = pair.Definition with { Provider = global::SyncShark.Core.Contracts.PairDef.GoogleDrive, RemoteRoot = "/", RemoteRootId = "folder-id" } } : pair;
    }

    internal static string ServiceWord(bool drive) => drive ? "GoogleDrive" : "Dropbox";

    /// <summary>Saves a picture of the shown element where the pictures of the window are asked for.</summary>
    internal static void Picture(FrameworkElement shown, string name)
    {
        if (Environment.GetEnvironmentVariable("SYNC_SHARK_GUI_SCREENSHOTS") is not { } directory) return;
        shown.UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(shown);
        WpfPng.Save(shown, (int)Math.Ceiling(shown.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(shown.ActualHeight * dpi.DpiScaleY), directory, name);
    }

    internal sealed class NamedAccountHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) => input is AccountList
            ? Task.FromResult(new ApiResult(ApiResult.Ok, new AccountInfo[] { new("account", "Account A", Provider: Host.Pairs.Single().Definition.Provider) }))
            : Host.Call(method, input, ct);
    }
}
