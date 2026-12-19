using Massdex.SyncShark.Desktop.Text;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using Massdex.SyncShark.Desktop.Views.Shared;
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
public sealed partial class XamlSmokeTests(WpfTestApp wpf, Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>Checks the focused Dropbox tree keeps or restores the inline ticks.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Focused_Dropbox_tree_keeps_or_restores_the_inline_ticks(bool save) => wpf.Run(_ => {
        var host=ReleasedCommandHost.Sample(); var external=new RecordingExternalActions();
        var page=new PairsViewModel(host,new RecordingDialogService {FolderToPick=AppContext.BaseDirectory,ConfirmResult=true},external,new(host,external));
        page.Add.ExecuteAsync().GetAwaiter().GetResult();
        page.NameDraft="Pair A"; page.BrowseLocal.ExecuteAsync().GetAwaiter().GetResult();
        var editor=new PairEditor {DataContext=page}; Layout(editor);
        var inline=FindVisualChildren<TreeView>(editor).Single(t=>t.Name=="Folders");
        Assert.DoesNotContain(FindVisualChildren<TextBox>(editor),b=>b.Name is "SearchBox" or "ChildNameBox");
        Assert.Equal(2,FindVisualChildren<FolderFilter>(editor).Count());
        Assert.Contains(FindVisualChildren<Button>(editor),b=>b.Command==page.Browser!.NewFolder);
        var root=Assert.IsType<FolderNode>(inline.Items[0]); root.Load.ExecuteAsync().GetAwaiter().GetResult();
        var first=root.Nodes.First()!; var second=root.Nodes.Last()!; first.Toggle.ExecuteAsync().GetAwaiter().GetResult();
        var window=new DropboxFolderBrowserWindow(page) {ShowInTaskbar=false,ShowActivated=false};
        var sendsBeforeClose=host.Sends;
        window.ContentRendered+=(_,_)=>{
            try {
                var focused=Assert.Single(FindVisualChildren<TreeView>(window)); Assert.Same(inline.ItemsSource,focused.ItemsSource);
                var boxes=FindVisualChildren<CheckBox>(focused).ToArray();
                Assert.True(boxes.Single(b=>b.DataContext==first).IsChecked);
                var box=boxes.Single(b=>b.DataContext==second); Assert.False(box.IsChecked); box.Command.Execute(box.CommandParameter);
                Assert.True(second.Included);
                sendsBeforeClose=host.Sends;
                var button=save?window.Footer.ConfirmButton:window.Footer.CancelButton;
                var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            } catch { window.Close(); throw; }
        };
        Assert.Equal(save,window.ShowDialog()); Assert.True(first.Included); Assert.Equal(save,second.Included);
        Assert.Equal(save?root.Address:first.Address,page.Chosen!.RemoteRoot);
        Assert.Equal(sendsBeforeClose,host.Sends); Assert.False(page.SelectedRow!.IsSaved);
    });

    /// <summary>Checks Enter in the focused browser searches or creates without cancelling.</summary>
    [Fact]
    public void Enter_in_the_focused_browser_searches_or_creates_without_cancelling() => wpf.Run(_ => {
        var host=ReleasedCommandHost.Sample(); var external=new RecordingExternalActions();
        var page=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external)); page.Add.ExecuteAsync().GetAwaiter().GetResult();
        var window=new DropboxFolderBrowserWindow(page) {ShowInTaskbar=false,ShowActivated=false};
        try {
            window.Show(); window.UpdateLayout(); Assert.False(window.Footer.CancelButton.IsDefault);
            var filter=Assert.Single(FindVisualChildren<FolderFilter>(window)); filter.ShowSearch();
            filter.SearchField.Text="Documents"; Enter(filter.SearchField); Assert.False(filter.FilterPopup.IsOpen);
            var match=Assert.Single(page.Browser!.Roots); Assert.Equal("Documents",match.Name); window.UpdateLayout();
            var tree=Assert.Single(FindVisualChildren<TreeView>(window)); ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(match)).IsSelected=true;
            var create=FindVisualChildren<Button>(window).Single(b=>b.Command==page.Browser.NewFolder);
            Assert.Same(match,create.CommandParameter); Assert.True(create.IsEnabled); Assert.True(window.IsVisible);
        } finally { window.Close(); }
        static void Enter(TextBox box) => box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(box),0,System.Windows.Input.Key.Enter) {RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent});
    });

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
            var detail = Assert.IsType<ContentControl>(runs.FindName("Panel"));
            var add = new PairEditor {DataContext=shell.PairsPage};
            var status = TestHost.ReadStatusAsync(host).GetAwaiter().GetResult();
            var confirm = new ConfirmWindow(new ConfirmRequest("Title", "Message", "Confirm", "Cancel",
                true));
            Layout((FrameworkElement)confirm.Content);
            Assert.IsType<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(confirm.Footer.ConfirmButton.Content);
            Assert.Equal("Confirm", System.Windows.Automation.AutomationProperties.GetName(confirm.Footer.ConfirmButton));
            Assert.Equal("Cancel", confirm.Footer.CancelButton.ToolTip);
            Assert.True(confirm.Footer.CancelButton.IsDefault && confirm.Footer.CancelButton.IsCancel);
            Assert.Same(confirm.Footer.CancelButton.Style, confirm.Footer.ConfirmButton.Style.BasedOn);
            Assert.Same(confirm.FindResource("AttentionBrush"), confirm.Footer.ConfirmButton.Foreground);
            Assert.Same(confirm.Footer.ConfirmButton.Foreground, FindVisualChildren<System.Windows.Shapes.Path>(confirm.Footer.ConfirmButton).Single().Stroke);
            var discard = new ConfirmWindow(new ConfirmRequest("Title", "Message", "Save", "Cancel", false, "Discard", IsAlternateDestructive: true));
            Assert.Same(confirm.Footer.ConfirmButton.Style, discard.Footer.AlternateButton.Style);
            Assert.Same(confirm.Footer.CancelButton.Style, discard.Footer.ConfirmButton.Style);
            var tray = new TrayFlyoutWindow { DataContext = shell.Tray };

            Assert.Equal(414, tray.Width);
            Assert.Equal(620, tray.Height);
            var rail = Assert.IsType<ColumnDefinition>(main.FindName("Sidebar"));
            var toggle = Assert.IsType<Button>(main.FindName("RailToggle"));
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(58, rail.Width.Value);
            Layout((FrameworkElement)main.Content);
            var nav=(ListBox)main.FindName("Rail");
            Assert.Equal(shell.Navigation.Count, nav.Items.Count);
            foreach(var entry in nav.Items) {
                var item=Assert.IsType<ListBoxItem>(nav.ItemContainerGenerator.ContainerFromItem(entry));
                var icon=Assert.Single(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(item));
                Assert.Equal(Visibility.Collapsed, Assert.Single(FindVisualChildren<TextBlock>(item)).Visibility);
                Assert.Equal(0,item.Padding.Left); Assert.Equal(new Thickness(0),icon.Margin);
                var left=icon.TranslatePoint(new Point(),item).X;
                Assert.True(left>=0 && left+icon.ActualWidth<=item.ActualWidth);
                Assert.InRange(Math.Abs(2*left+icon.ActualWidth-item.ActualWidth),0,2);
            }
            Layout((FrameworkElement)main.Content);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(196, rail.Width.Value);

            Layout(folderPairs);
            var openCard=Assert.Single(FindVisualChildren<ListBoxItem>(folderPairs),item=>item.IsSelected);
            var editor=Assert.Single(FindVisualChildren<Massdex.SyncShark.Desktop.Views.FolderPairs.PairEditor>(openCard));
            var picker=(ComboBox)editor.FindName("PairAccount");
            Assert.Same(folderPairs.FindResource("AccountPicker"),picker.Style);
            Assert.Contains(FindVisualChildren<ComboBox>((FrameworkElement)main.Content),box=>box.Name=="Account" && ReferenceEquals(box.Style,picker.Style));
            Assert.DoesNotContain(FindVisualChildren<TextBlock>(editor),text=>text.IsVisible && (ReferenceEquals(text.Style,folderPairs.FindResource("Caption")) || ReferenceEquals(text.Style,folderPairs.FindResource("SubTitle"))));
            var pairSettings=((Panel)editor.FindName("PairSettings")).Children;
            var firstSync=Assert.IsType<ContentControl>(pairSettings[0]); Assert.Same(folderPairs.FindResource("FirstSyncChoices"),firstSync.ContentTemplate); // the same first-sync body as the dialogs
            Assert.All(pairSettings.Cast<UIElement>().Skip(1),row=>Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(row)); // the app Settings page's own row, nothing laid out again
            var editorTabs=FindVisualChildren<TabControl>(editor).First(); editorTabs.SelectedIndex=3; folderPairs.UpdateLayout();
            FirstSyncRendered(firstSync,folderPairs.FindResource(typeof(Massdex.SyncShark.Desktop.Presentation.SettingRow))); editorTabs.SelectedIndex=0; folderPairs.UpdateLayout();
            var choiceDialog=new ConfirmWindow(new ConfirmRequest("Title","Message","Confirm","Cancel",true,Choices:new SyncChoices())); Layout((FrameworkElement)choiceDialog.Content);
            FirstSyncRendered((FrameworkElement)choiceDialog.Content,folderPairs.FindResource("StackedSettingRow"));
            var actions=FindVisualChildren<Button>(folderPairs).First(button=>button.ContextMenu?.Style==folderPairs.FindResource("WorkspaceMenu") && button.DataContext is PairInfo);
            Assert.Contains(actions.ContextMenu.Items.OfType<Separator>(),_=>true);
            Assert.NotEmpty(actions.ContextMenu.Items.OfType<MenuItem>());
            Assert.All(actions.ContextMenu.Items.OfType<MenuItem>(),item=>Assert.IsType<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(item.Icon));
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.Add));
            Assert.Contains(FindVisualChildren<Button>(folderPairs),
                button => ReferenceEquals(button.Command, shell.PairsPage.SyncAll));

            AssertDetailPanel(runs, shell.Runs, detail);
            var placementFlyout = new TrayFlyoutWindow { DataContext = shell.Tray };
            placementFlyout.ShowNearCursor(_ => false);
            Assert.False(placementFlyout.IsVisible);
            placementFlyout.ShowNearCursor(_ => true);
            Assert.True(placementFlyout.IsVisible);
            placementFlyout.Close();
            Layout(runs);
            var runsWindow = new Window { Content = runs, ShowActivated = false, ShowInTaskbar = false }; runsWindow.Show(); runsWindow.UpdateLayout();
            var selector = OpenPairFilter(runs);
            selector.SelectedItem = shell.Runs.PairOptions.Single(p => p.PairId == TestHost.ArchivePairId);
            shell.Runs.SyncNowCommand.Execute(null);
            Assert.Equal(shell.Runs.SelectedPair!.Name+": "+"Repair completed: 2 marked for sync", shell.Runs.ActionMessage);
            Assert.Same(shell.Runs.SelectedPair, selector.SelectedItem); runsWindow.Close();

            GC.KeepAlive(new object[]
            {
                main, folderPairs, runs, detail, add, confirm, tray,
            });
        });
    }

    [Fact]
    public void Home_selector_and_folder_cards_show_the_account_label() => wpf.Run(_ => WithHomeWindow((host,shell,main) =>
    {
        var accounts = Assert.Single(FindVisualChildren<ComboBox>(main), box => box.DataContext == shell && box.SelectedValuePath == "Key");
        Assert.Equal("Value", TextSearch.GetTextPath(accounts));
        Assert.Equal(string.Empty, accounts.SelectedValue);
        Assert.Contains(shell.AccountOptions, option => option.Key == TestHost.WorkAccountId && option.Value == "Work account");
        var selector=Assert.Single(FindVisualChildren<ComboBox>(main), box => box.DataContext == shell.CurrentViewModel && box.SelectedItem is PairOption);
        var pair=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel).Selected!.Definition;
        Assert.Equal(pair.Id,Assert.IsType<PairOption>(selector.SelectedItem).PairId);
        Assert.Equal(TestHost.DesignPairId,pair.Id);
        Assert.Contains("Work account", selector.ToolTip?.ToString());
        shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.PairsPage); main.UpdateLayout();
        Assert.Contains(FindVisualChildren<TextBlock>(main),line=>line.Text==$"{pair.LocalRoot}{Environment.NewLine}Work account: {pair.RemoteRoot}");
    }));

    [Fact]
    public async Task Activity_keeps_a_slow_paged_read_through_status_and_navigation()
    {
        var host=TestHost.CreateHost(); var reader=new TestHostProxy(host);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.ActivityRequestHook = async (q, ct) => {
            await release.Task.WaitAsync(ct);
            return await host.Call(HostMethods.For<ActivityRequest>(), q, ct);
        };
        ShellViewModel shell=null!; MainWindow window=null!; NavigationItem activity=null!;
        try {
            wpf.Run(_=>{
                shell=new(reader,new WpfUiDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
                shell.LoadAsync().GetAwaiter().GetResult();
                window=new MainWindow { DataContext=shell, ShowActivated=false, ShowInTaskbar=false }; window.Show();
                shell.Runs.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(shell.Runs.RunsEmptyState) && shell.Runs.RunsEmptyState==null && shell.Runs.Runs.Count>0) finished.TrySetResult(); };
                activity=shell.Navigation.Single(n=>n.ViewModel==shell.Runs); shell.SelectedNavigation=activity;
                shell.RefreshAsync().GetAwaiter().GetResult();
                window.UpdateLayout();
                var list = FindVisualChildren<ListBox>(window).Single(b => b.Name == "HistoryList");
                var activityView = FindVisualChildren<RunsView>(window).Single();
                Assert.Empty(list.Items);
                Assert.Single(reader.ActivityCalls);
                var shown = Assert.Single(FindVisualChildren<ContentControl>(activityView), c => c.IsVisible && ReferenceEquals(c.Template,window.FindResource("PageLoading")));
                shown.ApplyTemplate();
                var body = (FrameworkElement)list.Parent;
                var group = (FrameworkElement)VisualTreeHelper.GetChild(shown,0);
                var centre = group.TranslatePoint(new Point(group.ActualWidth/2,group.ActualHeight/2),body);
                Assert.InRange(Math.Abs(centre.X-body.ActualWidth/2),0,1);
                Assert.InRange(Math.Abs(centre.Y-body.ActualHeight/2),0,1);
                Assert.Equal(DesktopText.Get("ActivityReading"),shell.Runs.RunsEmptyState);
            });
            release.SetResult();
            await finished.Task;
            wpf.Run(_=>{
                Assert.Null(shell.Runs.RunsEmptyState);
                var nextPass=new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                reader.ActivityRequestHook=(_,ct)=>nextPass.Task.WaitAsync(ct);
                var count = shell.Runs.Runs.Count;
                shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel);
                shell.SelectedNavigation=activity; window.UpdateLayout();
                Assert.Single(reader.ActivityCalls);
                Assert.Equal(count,FindVisualChildren<ListBox>(window).Single(b=>b.Name=="HistoryList").Items.Count);
            });
        } finally { wpf.Run(_=>{shell?.Dispose(); if(window!=null){window.Hide();window.DataContext=null;window.Close();}}); }
    }

    [Fact]
    public void An_expanding_folder_displays_one_loading_row_where_its_child_will_appear() => wpf.Run(app =>
    {
        dynamic node=new System.Dynamic.ExpandoObject(); node.Expanded=false; node.Loading=true;
        var folder=new TreeViewItem { Header="Folder", DataContext=node };
        var child=new TreeViewItem {Header="Child"}; folder.Items.Add(child);
        var window=new Window {Content=new TreeView {Items={folder}}, ShowInTaskbar=false, ShowActivated=false};
        try {
            window.Show(); folder.IsExpanded=true; window.UpdateLayout();
            var fin=Assert.Single(FindVisualChildren<Image>(folder),image=>image.IsVisible);
            var header=FindVisualChildren<TextBlock>(folder).Single(b=>b.Text=="Folder");
            var position=fin.TranslatePoint(new Point(),folder); var label=header.TranslatePoint(new Point(),folder);
            Assert.True(position.X>label.X && position.Y>=label.Y+header.ActualHeight);
            Assert.Contains(FindVisualChildren<TextBlock>(folder),b=>b.IsVisible && b.Text==DesktopText.Get("LoadingRows"));
            node.Loading=false; window.UpdateLayout();
            Assert.True(child.IsVisible); Assert.False(fin.IsVisible);
            Assert.InRange(position.Y,child.TranslatePoint(new Point(),folder).Y,child.TranslatePoint(new Point(0,child.ActualHeight),folder).Y);
        } finally {window.Close();}
    });

    [Fact]
    public void An_empty_list_displays_loading_then_its_placeholder_then_real_rows() => wpf.Run(app =>
    {
        var list=new ListBox {Style=(Style)app.FindResource("ListRows"),Tag=true};
        var window=new Window {Content=list,ShowInTaskbar=false,ShowActivated=false};
        try { window.Show(); System.Windows.Automation.AutomationProperties.SetHelpText(list,"No folder pairs to show."); window.UpdateLayout();
        Assert.Empty(FindVisualChildren<ProgressBar>(list));
        var fin=Assert.Single(FindVisualChildren<Image>(list)); Assert.NotNull(fin.Source); Assert.True(fin.HasAnimatedProperties);
        Assert.Equal(16,fin.Width);
        Assert.Contains(FindVisualChildren<TextBlock>(list),b=>b.Text==DesktopText.Get("LoadingRows"));
        list.Tag=false; Layout(list); Assert.Empty(FindVisualChildren<Image>(list));
        Assert.Contains(FindVisualChildren<TextBlock>(list),b=>b.Text=="No folder pairs to show.");
        list.Items.Add("Pair A"); window.UpdateLayout(); Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));
        } finally { window.Close(); }
    });

    [Fact]
    public void Status_mark_honours_colour_symbols_and_combined() => wpf.Run(app =>
    {
        var key=nameof(StatusIconStyle); var prior=app.Resources[key];
        var window=new Window {ShowInTaskbar=false,ShowActivated=false};
        try {
            var mark=new ContentPresenter {Content=TrayState.Paused,ContentTemplate=(DataTemplate)app.FindResource("StatusMark")};
            window.Content=mark; window.Show();
            foreach(var mode in Enum.GetValues<StatusIconStyle>()) {
                app.Resources[key]=mode; window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout();
                var fin=FindVisualChildren<System.Windows.Shapes.Path>(mark).Single(p=>p.Name=="Fin");
                Assert.Same(mode==StatusIconStyle.Symbol ? mark.FindResource("Ink") : StatusColour.For(TrayState.Paused).Colour,fin.Fill);
                var corner=FindVisualChildren<Border>(mark).Single(b=>b.Name=="Corner");
                Assert.Equal(mode==StatusIconStyle.Colour ? Visibility.Collapsed : Visibility.Visible,corner.Visibility);
            }
        } finally { window.Close(); if(prior==null) app.Resources.Remove(key); else app.Resources[key]=prior; }
    });

    [Fact]
    public void Activity_explains_an_empty_search_in_the_list_area() => wpf.Run(_ =>
    {
        var host=TestHost.CreateHost();
        using var vm=new RunsViewModel(host,new SynchronousDispatcher(),host) { Search="nonmatching search term" };
        vm.ApplyPairsAsync(host.Pairs,true,requestedPair:TestHost.DesignPairId).GetAwaiter().GetResult();
        var view=new RunsView { DataContext=vm };
        Layout(view);
        var list=(ListBox)view.FindName("HistoryList");
        Assert.Empty(list.Items);
        var message=Assert.Single(FindVisualChildren<TextBlock>((FrameworkElement)list.Parent),t=>t.Text==DesktopText.Get("ActivityNoMatch"));
        Assert.Equal(Visibility.Visible,message.Visibility);
        Assert.True(message.ActualHeight>0);
    });

    [Fact]
    public void Completing_counts_does_not_resize_the_home_card() => wpf.Run(_ =>
    {
        var host=TestHost.CreateHost();
        // Counting: the same history read is still running, so the changes card shows the shared row loader.
        var release=new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader=new TestHostProxy(host){ReadPageHook=(_,ct)=>release.Task.WaitAsync(ct)};
        var countingVm=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{},reader:reader){PreviewCapacity=1};
        countingVm.ShowActivity(true);
        var countingView=new Massdex.SyncShark.Desktop.Views.Home.HomeView { DataContext=countingVm };
        Layout(countingView);
        var countingCard=Card(countingView,countingVm);
        var loader=Assert.Single(FindVisualChildren<Control>(countingCard),c=>ReferenceEquals(c.Template,countingCard.FindResource("LoadingRows")));
        Assert.Equal(Visibility.Visible,loader.Visibility);
        var counting=countingCard.DesiredSize.Height;
        // Settled: the read is over and the counts return; the loader is gone but the card keeps its height.
        var settledVm=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host.Commands,_ => Task.CompletedTask,_=>{},_=>{});
        var settledView=new Massdex.SyncShark.Desktop.Views.Home.HomeView { DataContext=settledVm };
        Layout(settledView);
        var settledCard=Card(settledView,settledVm);
        Assert.DoesNotContain(FindVisualChildren<Control>(settledCard),c=>c.Visibility==Visibility.Visible && ReferenceEquals(c.Template,settledCard.FindResource("LoadingRows")));
        Assert.Equal(counting,settledCard.DesiredSize.Height);
        release.SetResult(new(ApiResult.Ok,new LinePage([],0,null))); countingVm.StopHistory();
        static StackPanel Card(Massdex.SyncShark.Desktop.Views.Home.HomeView view,Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel vm) {
            var counts=FindVisualChildren<ItemsControl>(view).Single(c=>c.ItemsSource==vm.Counts);
            return Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(counts)));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closed_pair_picker_renders_selected_pair_name(bool notices) => wpf.Run(_ => WithHomeWindow((host,shell,main) =>
    {
        if (notices) shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel);
        main.UpdateLayout();
        var picker=notices ? OpenPairFilter(main) : FindVisualChildren<ComboBox>(main).Single(box=>box.SelectedItem is PairOption);
        picker.SelectedValue=TestHost.ArchivePairId;
        var pair=Assert.IsType<PairOption>(picker.SelectedItem);
        host.Commands.Call("pair.update",new PairUpdate(pair.PairId,Name:"Updated pair")).GetAwaiter().GetResult();
        main.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        main.UpdateLayout();
        Assert.Equal(pair.PairId,picker.SelectedValue);
        Assert.Equal("Updated pair",Assert.IsType<PairOption>(picker.SelectedItem).Name);
        if (!notices) {
            Assert.Contains("Updated pair", picker.ToolTip.ToString());
            picker.IsDropDownOpen = true; main.UpdateLayout();
            var item = (ComboBoxItem)picker.ItemContainerGenerator.ContainerFromItem(picker.SelectedItem);
            Assert.Contains(FindVisualChildren<TextBlock>(item), text => text.Text == "Updated pair");
            return;
        }
        var presenter=(ContentPresenter)picker.Template.FindName("SelectedContent",picker);
        var label=Assert.Single(FindVisualChildren<TextBlock>(presenter));
        Assert.Equal("Updated pair",label.Text); Assert.True(label.IsVisible && label.ActualWidth>0);
    }));

    [Fact]
    public void Home_selector_keeps_the_non_first_pair_when_status_replaces_it() => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try {
            main.Show(); main.UpdateLayout();
            var selector = Assert.Single(FindVisualChildren<ComboBox>(main), box => box.DataContext == shell.CurrentViewModel && box.SelectedItem is PairOption);
            selector.SelectedValue = TestHost.ArchivePairId;
            var choice = Assert.IsType<PairOption>(selector.SelectedItem);
            Assert.Equal(choice.PairId,Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel).SelectedPairId);
            const string renamed = "Renamed pair";
            // The command replaces the pair record and signals a real shell status refresh.
            host.Commands.Call("pair.update", new PairUpdate(choice.PairId, Name: renamed)).GetAwaiter().GetResult();
            main.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var selected = Assert.IsType<PairOption>(selector.SelectedItem);
            Assert.Equal(choice.PairId, selected.PairId);
            Assert.Equal(renamed, selected.Name);
            Assert.Equal(DesktopText.Format("PairAccountFormat",renamed,"Work account"), selector.ToolTip);
        } finally { main.Hide(); main.DataContext = null; main.Close(); }
    });

    /// <summary>Tray and page restoration deliver only unseen changes to the attached Home view.</summary>
    [Fact]
    public void Restoring_home_delivers_only_changed_headlines_to_the_visible_view() => wpf.Run(_=>{
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.ReadFile,ReadPath:"One.txt")};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"}};
        var host=new StatusPairsHost(new([a,b])); host.Set(a,b);
        var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{});
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",1,[],HostInfo.Ready,null,1),[a,b]),false); home.SelectedPairId=string.Empty;
        var heard=new List<string>(); var view=new Massdex.SyncShark.Desktop.Views.Home.HomeView(heard.Add) {DataContext=home};
        var window=new Window {Content=view,ShowActivated=false,ShowInTaskbar=false};
        window.IsVisibleChanged+=(_,_)=>home.ShowActivity(window.IsVisible);
        try {
            window.Show(); Assert.Contains("Pair A:",Assert.Single(heard)); heard.Clear();
            window.Hide(); window.Show(); Assert.Empty(heard);
            window.Hide(); host.Set(a,b with {Activity=b.Activity! with {Kind=global::SyncShark.Core.Contracts.PairActivityKind.Upload,ReadPath="Two.txt"}}); home.RefreshActivity(); Assert.Empty(heard);
            window.Show(); Assert.Equal("Pair B: Uploading 1 file",Assert.Single(heard)); heard.Clear();
            window.Content=null; window.UpdateLayout(); host.Set(a,b); home.RefreshActivity(); Assert.Empty(heard);
            window.Content=new Massdex.SyncShark.Desktop.Views.Home.HomeView(heard.Add) {DataContext=home}; window.UpdateLayout();
            Assert.Equal("Pair B: Reading 1 file",Assert.Single(heard));
        } finally { window.Hide(); window.Close(); }
    });

    /// <summary>Only bound attempts write diagnostics, off the UI thread, even when no host was ready.</summary>
    [Fact]
    public async Task Notice_attempt_logs_once_without_operands_and_a_failed_log_does_not_change_the_reply()
    {
        Task run = Task.CompletedTask;
        wpf.Run(_ => run = Check());
        await run;

        static async Task Check()
        {
            var ui = Environment.CurrentManagedThreadId;
            var lines = new List<string>();
            var name = Guid.NewGuid().ToString("N");
            using var live = new LiveHost(System.IO.Path.Combine(System.IO.Path.GetTempPath(), name), name, (line, _, _) => {
                Assert.NotEqual(ui, Environment.CurrentManagedThreadId);
                lines.Add(line);
                throw new System.IO.IOException("fixture");
            });
            var page = new ItemList("private-pair", ItemList.Notices, GroupBy: ItemList.ByReason, Group: "private-reason", Search: "private-search");
            await live.GetStatusAsync(default);
            await live.Call(HostMethods.ItemRetry, new ItemPath(page.Pair, "private-path"));
            await live.Call(HostMethods.For<ItemRename>(), new ItemRename(page.Pair, [], Preview: true));
            Assert.Empty(lines);
            var send = ((IStructuredHost)live).BindNoticeAction();
            var reply = await send(HostMethods.ItemRetry, page, default);
            var line = Assert.Single(lines);
            Assert.Equal(ApiResult.Unavailable, reply.Status);
            Assert.Contains(HostMethods.ItemRetry, line);
            Assert.Contains(reply.Status, line);
            Assert.DoesNotContain("private-", line);
            Assert.DoesNotContain(Environment.NewLine, line);
        }
    }

    /// <summary>A failed activity read publishes friendly text without losing its diagnostic.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public Task Failed_activity_read_shows_plain_banner_and_logs_the_reason(string theme) {
        Task run=Task.CompletedTask; wpf.Run(_=>run=Check()); return run;
        async Task Check() {
            using var stop=new CancellationTokenSource();
            var directory=System.IO.Directory.CreateTempSubdirectory();
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var uiThread=Environment.CurrentManagedThreadId;
            var fake=TestHost.CreateHost(); using var live=new LiveHost(hostPipe:Guid.NewGuid().ToString(),writeDiagnostic:async (text,settings,ct)=>{
                Assert.NotEqual(uiThread,Environment.CurrentManagedThreadId); Assert.Equal(stop.Token,ct);
                await gate.Task.WaitAsync(ct); await App.WriteDiagnostic(System.IO.Path.Combine(directory.FullName,"fixture.log"),text,settings,ct);
            });
            using var shell=new ShellViewModel(fake,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),live);
            shell.LoadAsync().GetAwaiter().GetResult();
            const string detail="Fixture pipe read failed";
            var wire=new StatusPairsHost(fake.Commands) {
                WatchLog=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(q.Generation+1,null,false){LastStatusChange=q.Generation==1?1:q.Generation+1})),
                PairPage=(_,_)=>throw new System.IO.IOException(detail)
            };
            var main=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
            var resources=Application.Current.Resources.MergedDictionaries; var previous=resources[0];
            try {
                resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
                main.Show(); main.UpdateLayout();
                var watch=live.WatchDisplays(wire,fake,1,null,stop.Token);
                main.UpdateLayout(); Assert.False(watch.IsCompleted);
                var banner=FindVisualChildren<TextBlock>(main).Single(b=>b.IsVisible && b.Text==shell.BannerText);
                FolderChangesRenderTests.PictureFile((FrameworkElement)banner.Parent,"Activity-read-banner",theme);
                Assert.Equal("Live activity unavailable",banner.Text); Assert.Empty(directory.GetFiles());
                gate.SetResult(); await watch;
                Assert.Contains(detail,System.IO.File.ReadAllText(Assert.Single(directory.GetFiles()).FullName));
            } finally { stop.Cancel(); main.Hide(); main.DataContext=null; main.Close(); directory.Delete(true); resources[0]=previous; }
        }
    }

    /// <summary>Both pickers offer the same ordered choices while Home keeps its default pair.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Home_and_activity_put_all_pairs_first_without_changing_the_home_selection(string theme) => wpf.Run(app=>{
        var resources=app.Resources.MergedDictionaries; var previous=resources[0];
        try {
            resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            WithHomeWindow((host,shell,main) =>
            {
                var picker=FindVisualChildren<ComboBox>(main).Single(c=>c.SelectedItem is PairOption);
                picker.IsDropDownOpen=true; main.UpdateLayout();
                var popup=(Popup)picker.Template.FindName("PART_Popup",picker);
                popup.Child.UpdateLayout(); FolderChangesRenderTests.PictureFile((FrameworkElement)popup.Child,"Home-pair-picker",theme);
                var ids=picker.Items.Cast<PairOption>().Select(p=>p.PairId).ToArray();
                Assert.Equal(host.Pairs.First().Definition.Id,picker.SelectedValue);
                Assert.Equal(string.Empty,ids[0]);
                picker.IsDropDownOpen=false; shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
                Assert.Equal(shell.Runs.PairOptions.Select(p=>p.PairId),ids);
            });
        } finally { resources[0]=previous; }
    });

    /// <summary>An open picker keeps its choices stable while the card and commands use the latest pair facts.</summary>
    [Fact]
    public void Open_home_picker_keeps_its_items_but_commands_and_card_follow_fresh_rows() => wpf.Run(_=>{
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="first",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.ReadFile,ReadPath:"First.txt")};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"},Notices=1,Activity=a.Activity! with {ReadPath="Other.txt"}};
        var host=new StatusPairsHost(new([a,b])); host.Set(a,b);
        string? noticeTarget=null;
        var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>Task.CompletedTask,_=>{},id=>noticeTarget=id);
        var status=TestHost.ReadStatusAsync(TestHost.CreateHost()).GetAwaiter().GetResult(); home.ApplyStatus(status,false); home.ShowActivity(true);
        var view=new Massdex.SyncShark.Desktop.Views.Home.HomeView {DataContext=home}; var win=new Window {Content=view,ShowActivated=false,ShowInTaskbar=false};
        try {
            win.Show(); win.UpdateLayout(); var picker=FindVisualChildren<ComboBox>(view).Single(c=>c.SelectedValuePath=="PairId");
            picker.IsDropDownOpen=true; var options=picker.ItemsSource; var first=picker.SelectedItem;
            int publishes=0; home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.PairOptions)) publishes++;};
            void Apply(params PairInfo[] rows) { host.Set(rows); home.ApplyStatus(status,false); win.UpdateLayout(); }
            Apply(a,b); a=a with {Activity=a.Activity! with {ReadPath="Latest.txt"}}; Apply(a,b);
            Assert.Same(first,picker.SelectedItem); Assert.Same(options,picker.ItemsSource); Assert.Same(host.Pairs.First(),home.Selected);
            Assert.Equal("Reading 1 file",home.PairState); Assert.Equal("Latest.txt",home.Selected!.Activity!.ReadPath); picker.SelectedValue="b"; Assert.Equal("b",home.SelectedPairId);
            home.NoticesPage.Execute(null); Assert.Equal("b",noticeTarget);
            Assert.Equal("Other.txt",home.Selected!.Activity!.ReadPath); Assert.NotNull(home.NoticeCountText); Assert.Equal("b",Assert.IsType<PairOption>(picker.SelectedItem).PairId);
            picker.SelectedValue="a"; Assert.Equal("Latest.txt",home.Selected!.Activity!.ReadPath); Assert.Null(home.NoticeCountText); Assert.Same(first,picker.SelectedItem);
            a=a with {ProblemText="Check connection"}; Apply(a,b); Assert.Equal(a.ProblemText,home.Selected!.ProblemText); Assert.Equal(0,publishes); Assert.Same(options,picker.ItemsSource);
            a=a with {Definition=a.Definition with {Name="Updated pair"}}; Apply(a,b); Assert.Equal(1,publishes); Assert.Equal("a",picker.SelectedValue); Assert.Equal("Updated pair",Assert.IsType<PairOption>(picker.SelectedItem).Name);
            picker.SelectedValue=string.Empty; win.UpdateLayout(); Assert.Equal(DesktopText.Get("ActivityAllPairs"),picker.ToolTip);
            picker.SelectedValue="a"; Apply(b); Assert.Equal("b",picker.SelectedValue); Apply(); Assert.Null(picker.SelectedItem); Assert.Null(home.SelectedPairId); Assert.Null(home.Card);
        } finally { home.ShowActivity(false); win.Close(); }
    });

    /// <summary>A dispatcher tick must repaint the remaining wait without asking the host for status.</summary>
    [Fact]
    public async Task Visible_wait_repaints_on_a_dispatcher_tick_without_another_status_read() {
        Task observation=Task.CompletedTask;
        wpf.Run(_=>observation=ObserveTick());
        await observation;

        static async Task ObserveTick() {
            var due=DateTimeOffset.UtcNow.AddMinutes(1);
            var pair=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.WaitForRetry,RetryAtUtc:due)};
            var host=new ReleasedCommandHost([pair]);
            var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{});
            home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[pair]),false);
            home.ShowActivity(true);
            try {
                // Paint a different remaining time; only the real Tick handler can replace it now.
                home.UpdateActivity(due.AddSeconds(-1)); var before=home.Card!.ProgressText;
                var repaint=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.Card) && home.Card?.ProgressText!=before) repaint.TrySetResult();};
                await repaint.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(home.CountdownEnabled);
            } finally { home.ShowActivity(false); }
        }
    }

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
                release.TrySetResult(); await original; Assert.Contains(page.Rows,row=>row.Path=="Child"); Assert.Equal(before,calls.Count);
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

    [Fact]
    public void Home_and_pair_cards_render_selected_pair_facts_without_global_pause() => wpf.Run(_ =>
    {
        var p = TestHost.Pair("a","A",@"C:\A","/A","account");
        var paused = p with {Definition=p.Definition with {Rules=p.Definition.Rules with {Paused=true}}};
        var problem = TestHost.Pair("b","B",@"C:\B","/B","account");
        problem = problem with {Definition=problem.Definition with {LastError="StoredKey"},ProblemText="Readable problem"};
        var host = new ReleasedCommandHost([paused,problem]);
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{});
        home.ApplyStatus(TestHost.ReadStatusAsync(TestHost.CreateHost()).GetAwaiter().GetResult(), false);
        var view = new Massdex.SyncShark.Desktop.Views.Home.HomeView {DataContext=home}; Layout(view);
        Assert.Contains(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(view), g=>g.IconName=="pause" && g.Name=="Symbol");
        home.SelectedPairId=problem.Definition.Id; Layout(view);
        Assert.Contains(FindVisualChildren<TextBlock>(view), b=>b.Text==problem.ProblemText);
        var external = new RecordingExternalActions();
        var pairs = new PairsView {DataContext=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external))}; Layout(pairs);
        Assert.Contains(FindVisualChildren<TextBlock>(pairs), b=>b.Text==paused.Definition.Name);
        Assert.Contains(FindVisualChildren<TextBlock>(pairs), b=>b.Text==$"{p.Definition.LocalRoot}{Environment.NewLine}account: {p.Definition.RemoteRoot}");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_activity_reuses_viewport_containers_and_keeps_the_selected_row_in_view(bool startsNewDay) => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        var pair = TestHost.Pair(TestHost.ReadStatusAsync(host).GetAwaiter().GetResult(), TestHost.DesignPairId);
        var log = TestHost.DesignAutoSyncLogAsync(host).GetAwaiter().GetResult();
        var today = DateTime.Today;
        var seedDay = startsNewDay ? today.AddDays(-1) : today;
        var seeds = Enumerable.Range(0, RunsViewModel.DisplayLimit)
            .Select(i => new RunLine(i, $"seed-{i}", true) with { At = seedDay.AddTicks(i) });
        var lines = seeds.Select((row, i) => row with { Pair = pair.Definition.Id, Log = log, RecordStart = i, RecordEnd = i + 1 }).Reverse().ToList();
        var reader = new TestHostProxy(host) { ActivityRequestHook = (q, _) => {
            var rows = lines.Take(RunsViewModel.DisplayLimit).Select(row => new HistoryRow(row, null, pair.Definition.Name)).ToArray();
            var end = rows[0].Line.RecordEnd!.Value;
            var next = q with { Action = ActivityRead.Older, Growth = null,
                Positions = [new(pair.Definition.Id, log, RunsViewModel.DisplayLimit, 0, end, Current: true)],
                Anchor = rows.Select(r => new HistoryKey(pair.Definition.Id, log, r.Line.RecordStart!.Value, r.Line.RecordEnd!.Value)).ToArray() };
            return Task.FromResult(new ApiResult(ApiResult.Ok, new ActivityPage(rows, next, true)));
        } };
        host.LiveLinesReceived += (_, e) => lines.Insert(0, e.Lines.Single());
        using var vm = new RunsViewModel(reader, new SynchronousDispatcher(), reader) { Period = "SevenDays" };
        vm.ApplyPairsAsync([pair with { CurrentLog = log }], true).GetAwaiter().GetResult();
        var view = new RunsView { DataContext = vm };
        var window = new Window { Content = view, Width = 900, Height = 360, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show(); Settle(window);
            var list = (ListBox)view.FindName("HistoryList");
            Assert.Equal(RunsViewModel.DisplayLimit, list.Items.Count);
            Assert.Equal(seedDay, Assert.Single(vm.Runs,r=>r.Heading.HasValue).Heading);
            var selected = vm.Runs[vm.Runs.Count / 2];
            list.SelectedItem = selected; list.ScrollIntoView(selected); Settle(window);
            var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(selected)!;
            var rowHeight = first.ActualHeight;
            var anchor = first.TranslatePoint(new Point(), list).Y;
            var seen = FindVisualChildren<ListBoxItem>(list).ToHashSet();
            // WPF caches a page on either side of the viewport, including partially visible rows.
            var page = (int)Math.Ceiling(list.ActualHeight / rowHeight) + 1;
            var initial = seen.Count;
            Assert.InRange(initial, 1, 3 * page);
            var afterFirst = initial;
            for (int i = 0; i < 3; i++) {
                var line = host.EmitLiveLineWithSequence(log,RunsViewModel.DisplayLimit+i+1,$"live-{i}",true); Settle(window);
                Assert.Contains(vm.Runs, r => r.Line == line);
                Assert.Equal(startsNewDay ? new[] { today, seedDay } : [seedDay], vm.Runs.Where(r=>r.Heading.HasValue).Select(r=>r.Heading!.Value));
                Assert.Same(selected, list.SelectedItem); Assert.Same(selected, vm.Detail);
                var current = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(selected));
                Assert.InRange(Math.Abs(current.TranslatePoint(new Point(), list).Y - anchor), 0, 1);
                var realized = FindVisualChildren<ListBoxItem>(list).ToArray();
                Assert.InRange(realized.Length, 1, 3 * page);
                seen.UnionWith(realized);
                if (i == 0) afterFirst = seen.Count;
            }
            output.WriteLine($"{list.Items.Count} rows; {initial} initial, {seen.Count} distinct containers; {page} per viewport");
            if (startsNewDay) Assert.Equal(afterFirst, seen.Count); // Only the new group can remount the viewport.
            else Assert.InRange(seen.Count, 1, 3 * page);
        } finally { window.Close(); }
    });

    [Fact]
    public void Activity_row_shows_only_leaf_action_and_recorded_size_with_the_path_in_its_tooltip() => wpf.Run(app =>
    {
        const string path = "Projects/A long intermediate directory/Another intermediate directory/Reports/example.txt";
        var row = new RunLineRowViewModel(new(1,"pair","log",null,new global::SyncShark.Cli.Shared.RunEvent(global::SyncShark.Cli.Shared.RunEventKind.Effect,"Upload",path,"","Remote") {Size=0}), new("pair","Pair A",false));
        var view = new ContentControl { Content = row, ContentTemplate = (DataTemplate)app.FindResource("ActivityRow"), HorizontalContentAlignment=HorizontalAlignment.Stretch };
        Layout(view);
        view.Width=400; Layout(view);
        Assert.Equal("Uploaded to Dropbox",FindVisualChildren<TextBlock>(view).Single(t=>t.Name=="ActionSubtitle").Text);
        Assert.Equal("example.txt",row.Title);
        Assert.Equal(path,FindVisualChildren<Border>(view).Single(b=>b.Name=="Frame").ToolTip);
        Assert.DoesNotContain(FindVisualChildren<TextBlock>(view), e=>e.Text.Contains("Projects"));
        Assert.Equal("0 B",FindVisualChildren<TextBlock>(view).Single(t=>t.Name=="Size").Text);
    });

    [Fact]
    public void A_single_expanded_pair_scrolls_to_its_bottom_and_stays_open_on_refresh() => wpf.Run(app =>
    {
        var pair = TestHost.Pair("a", "Pair A", @"C:\A", "/A", "account");
        var host = new ReleasedCommandHost([pair]);
        var external = new RecordingExternalActions();
        var vm = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        var view = new PairsView { DataContext = vm, Height = 220 };
        Layout(view);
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
            var selector = OpenPairFilter(page);
            var repair = FindVisualChildren<Button>(page).Single(b => b.Command == shell.Runs.SyncNowCommand);
            Assert.True(selector.IsTabStop && repair.IsTabStop && repair.ActualWidth > 0);
            Assert.True(selector.IsVisible);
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
            main.Width = 900; main.UpdateLayout(); Assert.InRange(selector.ActualWidth, fullText.DesiredSize.Width, selector.MaxWidth);
        }
        finally { main.Hide(); main.DataContext = null; main.Close(); }
    });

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
                if (page.ViewModel != shell.Runs) continue;
                var list = FindVisualChildren<ListBox>(main).Single(b => b.Name == "HistoryList");
                var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                var time = FindVisualChildren<TextBlock>(row).Single(b => b.Name == "Time");
                var activity = Assert.IsType<RunLineRowViewModel>(row.Content);
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(row);
                Assert.Equal($"{activity.Title} {activity.Subtitle}",peer.GetName());
                Assert.Equal(activity.TimeText,time.Text); Assert.NotNull(activity.At);
                Assert.Equal(activity.At.Value.LocalDateTime.ToString("G"),time.ToolTip); Assert.True(time.IsVisible);
            }
            Layout((FrameworkElement)tray.Content); var trayHeader=CheckHeader((FrameworkElement)tray.Content);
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
                Assert.Equal(DesktopText.Get("AppSubtitle"), header.Subtitle);
                var funnel = (Button)header.Filters.FindName("Funnel");
                Assert.True(funnel.TranslatePoint(new Point(funnel.ActualWidth,0),header).X <= header.AfterFilter!.TranslatePoint(new Point(),header).X);
                Assert.True(account.TranslatePoint(new Point(account.ActualWidth,0),header).X <= last.TranslatePoint(new Point(),header).X);
            }
            Assert.InRange(Math.Abs(header.ActualWidth - last.TranslatePoint(new Point(last.RenderSize.Width + ((FrameworkElement)last).Margin.Right, 0), header).X), 0, 1);
            Assert.Equal(32, FindVisualChildren<ToggleButton>(account).Single().ActualWidth);
            return header;
        }
    });

    [Fact]
    public void Detached_menu_and_generated_stock_entry_report_default_templates() => wpf.Run(_ =>
    {
        var menu = new ContextMenu(); menu.Items.Add("Example"); menu.IsOpen=true;
        try { menu.UpdateLayout(); Assert.Equal(BaseValueSource.DefaultStyle,TemplateSource(menu));
            var entry=Assert.IsType<MenuItem>(menu.ItemContainerGenerator.ContainerFromIndex(0)); Assert.Equal(BaseValueSource.DefaultStyle,TemplateSource(entry));
        } finally {menu.IsOpen=false;}
    });

    [Fact]
    public void Disabled_menu_entries_dim_and_allow_their_reason_tooltip() => wpf.Run(_ =>
    {
        var item = Presentation.WorkspaceMenuItem.Entry("Repair", "sync");
        item.ToolTip = "Host unavailable";
        Layout(item);
        Assert.Equal(1d, item.Opacity);
        item.IsEnabled = false;
        Assert.Equal(0.5, item.Opacity);
        Assert.True(ToolTipService.GetShowOnDisabled(item));
    });

    [Fact]
    public void Menu_headers_render_underscores_literally() => wpf.Run(_ =>
    {
        var item = Presentation.WorkspaceMenuItem.Entry("Client_Files", "folder");
        Layout(item);
        Assert.Contains(FindVisualChildren<TextBlock>(item), label => label.Text == "Client_Files");
    });

    [Fact]
    public void Render_check_shell_routes_to_the_Settings_view() => wpf.Run(app =>
    {
        var host = TestHost.CreateHost();
        using var themes = RenderThemes(app);
        using var shell = RenderShell(host, themes);
        shell.SelectedNavigation = Assert.Single(shell.Navigation, n => n.ViewModel is global::Massdex.SyncShark.Desktop.ViewModels.Settings.SettingsViewModel);
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try { main.Show(); main.UpdateLayout(); Assert.Single(FindVisualChildren<global::Massdex.SyncShark.Desktop.Views.Settings.SettingsView>(main)); }
        finally { main.DataContext = null; main.Close(); }
    });

    private static void WithHomeWindow(Action<FakeHostClient,ShellViewModel,MainWindow> check)
    {
        var host=TestHost.CreateHost();
        using var shell=RenderShell(host);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main=new MainWindow { DataContext=shell, ShowActivated=false, ShowInTaskbar=false };
        try {
            main.Show();
            main.UpdateLayout();
            check(host,shell,main);
        } finally { main.Hide(); main.DataContext=null; main.Close(); }
    }

    private static ThemeService RenderThemes(App app) => new(app, System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString(), "theme.txt"));

    private static ShellViewModel RenderShell(FakeHostClient host, ThemeService? themes = null) =>
        new(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands, themes);

    private static BaseValueSource TemplateSource(Control control) => DependencyPropertyHelper.GetValueSource(control, Control.TemplateProperty).BaseValueSource;

    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Workspace_surfaces_and_detached_popups_have_house_templates(string theme) => wpf.Run(app =>
    {
        var dictionaries = app.Resources.MergedDictionaries; var prior = dictionaries[0];
        dictionaries[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
        var host = TestHost.CreateHost();
        using var themes = RenderThemes(app);
        using var shell = RenderShell(host, themes);
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        var tray = new TrayFlyoutWindow { DataContext = shell.Tray, ShowActivated = false, ShowInTaskbar = false };
        var dialog = new ConfirmWindow(new ConfirmRequest("Title","Message","OK","Cancel",false)) { ShowActivated=false,ShowInTaskbar=false };
        var findings = new HashSet<string>();
        try {
            shell.LoadAsync().GetAwaiter().GetResult(); main.Show();
            Assert.Contains(shell.Navigation, n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel);
            foreach (var item in shell.Navigation) {
                shell.SelectedNavigation = item; var name = item.ViewModel.GetType().Name; Surface(main,name);
                if (item.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel files) { files.ToggleView.Execute(null); Surface(main,name+"-grid"); }
                foreach (var tabs in FindVisualChildren<TabControl>(main).Where(c=>c.IsVisible).ToArray()) {
                    for (int i=0;i<tabs.Items.Count;i++) { tabs.SelectedIndex=i; Surface(main,name+"-tab"+i); }
                }
            }
            var source=new global::Massdex.SyncShark.Desktop.Tests.ViewModels.FilesReadTests.Source {Children=[new("Note.txt",false),new("Reports",true)]};
            var actions=new RecordingExternalActions();
            var fileModel=new global::Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel(source,new global::Massdex.SyncShark.Desktop.ViewModels.Connections.ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
            fileModel.Scope("account");fileModel.Visit(new("account","Parent/Child/Deep"));fileModel.SetVisible(true);
            var filesView=new global::Massdex.SyncShark.Desktop.Views.Files.FilesView {DataContext=fileModel};
            var filesWindow=new Window {Content=filesView,Width=900,Height=600,ShowActivated=false,ShowInTaskbar=false};
            try {filesWindow.Show(); filesWindow.UpdateLayout(); var path=(ItemsControl)filesView.FindName("Breadcrumb");path.Width=1; filesWindow.UpdateLayout();
                var list=(ListBox)filesView.FindName("List");Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));list.SelectedIndex=0;Surface(filesWindow,"Files-list-overflow");
                fileModel.ToggleView.Execute(null);filesWindow.UpdateLayout();Assert.NotNull(((ListBox)filesView.FindName("Bands")).ItemContainerGenerator.ContainerFromIndex(0));Surface(filesWindow,"Files-grid-overflow");
            } finally {fileModel.SetVisible(false); filesWindow.Close();}
            tray.Show(); Surface(tray,"Tray");
            OpenMenu(TrayController.BuildMenu(shell.Tray), main,"Tray-right-click");
            dialog.Show(); Surface(dialog,"Confirm");
            shell.PairsPage.Add.ExecuteAsync().GetAwaiter().GetResult();
            var form = new PairEditor { DataContext = shell.PairsPage };
            var window = new Window { Content=form, ShowActivated=false,ShowInTaskbar=false }; try { window.Show(); Surface(window,"AddPair"); } finally { window.Close(); }
            Assert.Empty(findings);
        } finally { dialog.Close(); tray.Close(); main.Hide(); main.DataContext=null; main.Close(); dictionaries[0]=prior; }

        void Inspect(FrameworkElement root, string name) {
            root.UpdateLayout();
            var checkedControls = FindVisualChildren<Control>(root).Prepend(root as Control).OfType<Control>().Where(c => global::Massdex.SyncShark.Desktop.Tests.Layout.SourceTextFenceTests.HouseKind(c.GetType())).ToArray();
            if (checkedControls.Length == 0) findings.Add($"{name} / {theme}: no house control was checked");
            foreach(var c in checkedControls) {
                var source = TemplateSource(c);
                if (source == BaseValueSource.DefaultStyle) findings.Add($"{name} / {theme}: {c.GetType().Name} {c.Name} {source}");
                if (c is MenuItem m && (m is not Massdex.SyncShark.Desktop.Presentation.WorkspaceMenuItem || m.Icon is not Massdex.SyncShark.Desktop.Presentation.CommandGlyph || string.IsNullOrWhiteSpace(m.Header?.ToString()))) findings.Add($"{name} / {theme}: missing house menu item, icon or label");
            }
        }
        void Surface(Window window,string name) {
            window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); Inspect((FrameworkElement)window.Content,name);
            InspectChoices(window,name);
            foreach(var header in FindVisualChildren<PageHeader>(window).Where(h=>h.IsVisible)) {
                if (header.Filters.FindName("Funnel") is not Button {IsVisible:true} opener) continue;
                opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var popup=(Popup)header.Filters.FindName("FilterPopup"); try { Assert.True(popup.IsOpen); var child=(FrameworkElement)popup.Child; Inspect(child,name+"-filter"); InspectChoices(child,name+"-filter"); } finally { popup.IsOpen=false; }
            }
        }
        void InspectChoices(FrameworkElement root,string name) {
            var anchorTip = FindVisualChildren<FrameworkElement>(root).FirstOrDefault(e=>e.IsVisible && e.ToolTip!=null);
            if (anchorTip!=null) {
                var tip=anchorTip.ToolTip as ToolTip ?? new ToolTip {Content=anchorTip.ToolTip}; tip.PlacementTarget=anchorTip; tip.IsOpen=true;
                try { Inspect(tip,name+"-tooltip"); } finally { tip.IsOpen=false; }
            }
            foreach(var box in FindVisualChildren<ComboBox>(root).Where(b=>b.IsVisible && b.IsEnabled).ToArray()) {
                box.IsDropDownOpen=true; try { if(box.Template.FindName("PART_Popup",box) is Popup {Child:FrameworkElement child}) Inspect(child,name+"-picker"); } finally {box.IsDropDownOpen=false;}
            }
            foreach(var anchor in FindVisualChildren<FrameworkElement>(root).Where(c=>c.IsVisible && c.ContextMenu!=null).ToArray()) OpenMenu(anchor.ContextMenu,anchor,name+"-menu");
        }
        void OpenMenu(ContextMenu menu,FrameworkElement anchor,string name) {
            menu.PlacementTarget=anchor; menu.IsOpen=true;
            try { Inspect(menu,name); Submenus(menu.Items,name); } finally { menu.IsOpen=false; }
        }
        void Submenus(ItemCollection items,string name) {
            foreach (var item in items.OfType<MenuItem>().Where(m=>m.HasItems && m.IsVisible)) {
                item.IsSubmenuOpen=true;
                try { if(item.Template.FindName("PART_Popup",item) is Popup {Child:FrameworkElement child}) { Inspect(child,name+"-submenu"); Submenus(item.Items,name+"-submenu"); } } finally {item.IsSubmenuOpen=false;}
            }
        }
    });

    [Fact]
    public void Show_and_period_pickers_own_their_items_and_write_back_on_every_page() => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        var status = TestHost.ReadStatusAsync(host).GetAwaiter().GetResult();
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{});
        home.ApplyStatus(status,false);
        using var runs = new RunsViewModel(host,new SynchronousDispatcher(),host) { RetentionDays = 14 };
        runs.ApplyPairsAsync(status.Pairs,true,scope:("docs",true)).GetAwaiter().GetResult();
        using var trayModel = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(host,new SynchronousDispatcher(),host.Commands,()=>{},()=>{},_ => Task.CompletedTask,()=>{});
        trayModel.ApplyStatus(status,false,true);
        var homeView = new Massdex.SyncShark.Desktop.Views.Home.HomeView { DataContext = home };
        var runsView = new RunsView { DataContext = runs };
        var homeWindow = new Window { Content = homeView, Width = 1200, Height = 800, ShowActivated = false, ShowInTaskbar = false };
        var runsWindow = new Window { Content = runsView, Width = 1200, Height = 800, ShowActivated = false, ShowInTaskbar = false };
        var tray = new TrayFlyoutWindow { DataContext = trayModel, ShowActivated = false };
        try {
            homeWindow.Show(); runsWindow.Show(); tray.Show();
            ComboBox[] Pickers(FrameworkElement root) => [.. new[] { "ActivityShow", "ActivityPeriod" }.Select(key => FindVisualChildren<ComboBox>(root).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == DesktopText.Get(key)))];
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

    private static ComboBox OpenPairFilter(FrameworkElement page)
    {
        var header = FindVisualChildren<PageHeader>(page).Single();
        var height = header.ActualHeight;
        ((Button)header.Filters.FindName("Funnel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var popup = (Popup)header.Filters.FindName("FilterPopup");
        header.Dispatcher.Invoke(() => {},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        ((FrameworkElement)popup.Child).UpdateLayout(); page.UpdateLayout();
        Assert.True(popup.IsOpen); Assert.Equal(height,header.ActualHeight);
        var clear = FindVisualChildren<Button>(popup.Child).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == DesktopText.Get("ClearFilters"));
        Assert.Same(header.FindResource("LinkButton"), clear.Style);
        Assert.Equal("close", Assert.Single(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(clear)).IconName);
        var picker = FindVisualChildren<ComboBox>(popup.Child).Single(box => box.Name is "Pair" or "NoticePair");
        var search = (TextBox)header.Filters.FindName("SearchField");
        if (search.IsVisible) {
            Assert.Equal(picker.ActualHeight, search.ActualHeight);
            Assert.All(FindVisualChildren<ComboBox>(popup.Child), box => Assert.True(box.TranslatePoint(new Point(), search).Y >= search.ActualHeight));
        }
        // Escape from inside the box closes it; the funnel opens it again.
        picker.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(popup.Child), 0, System.Windows.Input.Key.Escape) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
        Assert.False(popup.IsOpen);
        ((Button)header.Filters.FindName("Funnel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        header.Dispatcher.Invoke(() => {},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.True(popup.IsOpen);
        return picker;
    }

    // Both first-sync choices render, each in a setting row laid out by rowStyle (directly or as the host's base style).
    internal static void FirstSyncRendered(FrameworkElement scope,object rowStyle)
    {
        foreach (var key in new[] { "DiffersChoice", "OneSideChoice" })
        {
            var box = Assert.Single(FindVisualChildren<ComboBox>(scope), b => ReferenceEquals(b.Style, scope.FindResource(key)));
            Assert.NotEmpty(box.Items); Assert.NotNull(box.SelectedItem); Assert.False(string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(box)));
            var style = Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(box.Parent).Style;
            Assert.Same(rowStyle, style.BasedOn ?? style);
        }
    }

    internal static void Settle(Window window)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static void Layout(FrameworkElement element)
    {
        element.ApplyTemplate();
        element.Measure(new Size(1200, 800));
        element.Arrange(new Rect(0, 0, 1200, 800));
        element.UpdateLayout();
    }

    private static void AssertDetailPanel(RunsView view, RunsViewModel model, ContentControl panel)
    {
        var row = new RunLineRowViewModel(new RunLine(1,"file changed",false), new PairOption("pair","Pair A",false));
        model.Detail = row;
        Layout(view);
        Assert.Same(row, panel.Content);
        Assert.Same(view.FindResource("DetailPanel"), panel.ContentTemplate);
        Assert.Contains(FindVisualChildren<TextBlock>(panel), text => text.Text == row.PairName);
    }

    internal static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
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
