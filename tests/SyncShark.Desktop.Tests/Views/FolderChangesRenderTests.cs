using System.Windows.Media;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Notices;
using Massdex.SyncShark.Desktop.Views.Shared;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Every folder screen lays out and shows its words, one screen per test, in both themes.</summary>
/// <param name="wpf">Runs each screen on the application dispatcher.</param>
[Collection(nameof(WpfCollection))]
public sealed class FolderChangesRenderTests(WpfTestApp wpf)
{
    private static readonly PairInfo Pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account");

    // The page of one saved pair whose Photos folder is not synced.
    private static async Task<(ReleasedCommandHost Host,PairsViewModel Page)> Open() {
        var host=new ReleasedCommandHost([Pair]);
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos","both",null,null)],false));
        var page=Page(host,new RecordingDialogService()); await page.LoadExclusions(); return (host,page);
    }

    /// <summary>The Exclusions tab lists the folder that is not synced.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Exclusions_tab_renders(string theme) {
        var (_,page)=await Open();
        Themed(theme,screen=>{
            var pairs=new PairsView {DataContext=page}; screen.Layout(pairs,860,620);
            Tree(pairs).OfType<TabControl>().First(tab=>tab.ActualWidth>0).SelectedIndex=2; pairs.UpdateLayout();
            screen.Picture(pairs,"Exclusions","Photos");
        });
    }

    /// <summary>A long folder realizes the same few rows whatever its length, and its last row can be reached.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Expanded_folders_realize_only_visible_rows(string theme) => Themed(theme,screen=>{
        Assert.Equal(ExpandedFolders(80),ExpandedFolders(815));
        int[] ExpandedFolders(int count) {
            var files=Enumerable.Range(1,count).Select(i=>new FolderChild($"File {i}.txt",false)).ToArray();
            var listing=new SelectionHost(Pair.Definition with {RemoteRoot="/"},ApiResult.Ok,ApiResult.Ok) {
                ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,files))
            };
            var expanded=new PairsView {DataContext=Page(listing,new RecordingDialogService())}; screen.Layout(expanded,860,620);
            var trees=Tree(expanded).OfType<TreeView>().ToArray(); Assert.Equal(2,trees.Length);
            return trees.Select(tree=>{
                var root=Assert.IsType<FolderNode>(tree.Items[0]); root.OpenChildren().GetAwaiter().GetResult(); expanded.UpdateLayout();
                Assert.Equal(count,root.Nodes.Length); screen.Picture(expanded,$"Expanded-{tree.Name}",files[0].Name);
                var branch=Assert.IsType<TreeViewItem>(tree.ItemContainerGenerator.ContainerFromItem(root));
                var realized=XamlSmokeTests.FindVisualChildren<TreeViewItem>(branch).Count();
                Assert.InRange(realized,1,count-1);
                var scroll=Tree(tree).OfType<ScrollViewer>().First();
                var wheel=new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,-120) {RoutedEvent=UIElement.PreviewMouseWheelEvent};
                branch.RaiseEvent(wheel); Assert.False(wheel.Handled); wheel.RoutedEvent=UIElement.MouseWheelEvent; branch.RaiseEvent(wheel);
                expanded.UpdateLayout(); Assert.True(scroll.VerticalOffset>0);
                scroll.ScrollToBottom(); expanded.UpdateLayout();
                var last=Assert.IsType<TreeViewItem>(branch.ItemContainerGenerator.ContainerFromItem(root.Nodes[^1]));
                Assert.InRange(last.TranslatePoint(new Point(),tree).Y,0,tree.ActualHeight);
                root.Expanded=false; expanded.UpdateLayout(); return realized;
            }).ToArray();
        }
    });

    /// <summary>The Save box offers the first-sync choices of a folder that syncs again and names what a one-side outcome removes.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Save_box_renders_each_folder(string theme) {
        var (host,_)=await Open();
        var form=new FolderSave(host,"p",[new("Photos",Both,Synced),new("Archive",Synced,Dropbox)]); await form.Preview(); Assert.True(form.Ready);
        Themed(theme,screen=>{
            var content=SaveBox(screen,form); screen.Picture(content,"Save","Confirm Folder Changes");
            Assert.True(form.Rows[0].ShowChoices); XamlSmokeTests.FirstSyncRendered(content,content.FindResource("StackedSettingRow")); // the Synced row offers both first-sync choices
            form.Rows[0].Outcome=Pc; content.UpdateLayout(); screen.Picture(content,"Save-PC-only","Sync Shark removes the copy of Photos from Dropbox."); Assert.Contains(Pc.Text,Drawn(content,form.Rows[0]));
        });
        var drive=PairsPageTests.ServicePair(true);
        var driveHost=new ReleasedCommandHost([drive]);
        await driveHost.Call("pair.setExclusion",new SetExclusion(drive.Definition.Id,[new("Photos","both",null,null)],false));
        var again=new FolderSave(driveHost,drive.Definition.Id,[new("Photos",Both,Synced,new SyncChoices {Rejoin=true,Service=ClientText.Service(drive.Definition)})]);
        await again.Preview();
        Assert.True(again.Ready);
        Themed(theme,screen=>{
            var content=SaveBox(screen,again);
            screen.Picture(content,"Save-Drive","Confirm Folder Changes");
            var row=Assert.Single(again.Rows);
            Assert.True(row.ShowChoices);
            var offered=Tree(content).OfType<ComboBox>().Select(box=>box.ItemsSource).OfType<IEnumerable<FirstSyncOption>>();
            Assert.Contains(offered,options=>options.Select(option=>option.Value).Order().SequenceEqual([FolderStateChange.Keep,FolderStateChange.Match]));
        });
    }

    /// <summary>A mixed folder shows its plan and no selection. Picking Synced includes its children and refreshes the box.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Save_box_offers_synced_on_a_dash_and_replaces_the_nested_rows(string theme) {
        var (host,_)=await Open(); var dialogs=new RecordingDialogService();
        var page=Page(new RecordingHost(host) { Listing=read=>new(ApiResult.Ok,new FolderChild[]{new(read.Path.Length==0?"Photos":"Spring",true)}) },dialogs);
        await Click(page,"remote","Photos/Spring");
        var rendered=false;
        dialogs.EditFolders=form=>{
            Themed(theme,screen=>{
                var content=SaveBox(screen,form); screen.Picture(content,"Save-items",ClientText.Get(ClientKey.FolderPartlyTicked));
                Assert.Contains(form.Rows,row=>row.Path=="Photos/Spring");
                var parent=form.Rows.First(); Assert.Equal("Photos",parent.Path); Assert.True(parent.PartlyTicked);
                Assert.Contains(ClientText.Get(ClientKey.FolderPartlyTicked),Drawn(content,parent)); Assert.Contains(Synced.Text,Drawn(content,parent));
                var picker=Tree(content).OfType<ComboBox>().Single(box=>box.DataContext==parent && box.ItemsSource==parent.Outcomes);
                Assert.Null(picker.SelectedItem); picker.SetCurrentValue(ComboBox.SelectedItemProperty,Synced); content.UpdateLayout();
                var whole=Assert.Single(form.Rows); Assert.Equal(Synced,whole.Selection); Assert.False(whole.PartlyTicked);
                Assert.DoesNotContain(ClientText.Get(ClientKey.FolderPartlyTicked),Drawn(content,whole));
                screen.Picture(content,"Save-whole",Synced.Text); rendered=true;
            });
            return false;
        };
        await page.Save.ExecuteAsync(); Assert.True(rendered,page.ErrorMessage); Assert.True(page.Edited);
    }

    /// <summary>A row of the Save box that is taller than its window can be scrolled to its last line.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Save_box_scrolls_a_tall_row_to_its_last_line(string theme) {
        var (host,_)=await Open();
        var form=new FolderSave(host,"p",[new("Photos",Both,Synced)]); await form.Preview(); Assert.True(form.Ready);
        Themed(theme,screen=>{
            var content=SaveBox(screen,form); var list=Tree(content).OfType<ListBox>().Single();
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(form.Rows[0]);
            screen.Layout(content,540,(int)row.ActualHeight); // a window as high as the row: its title and buttons leave the list less
            var last=Tree(row).OfType<TextBlock>().Last(text=>text.ActualWidth>0); double End()=>last.TranslatePoint(new(0,last.ActualHeight),list).Y;
            Assert.True(End()>list.ActualHeight);
            Tree(list).OfType<ScrollViewer>().First().ScrollToBottom(); content.UpdateLayout();
            Assert.InRange(End(),0,list.ActualHeight); screen.Picture(content,"Save-scrolled","Confirm Folder Changes");
        });
    }

    /// <summary>A new pair's Save box shows its question, folders and first-sync choices together.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Save_box_of_a_new_pair_renders_its_question_and_choices(string theme) {
        var (host,_)=await Open();
        var question=new ConfirmRequest("Add Pair","Pair B\nC:\\Other\n/Other","Create Pair","Cancel",false,Choices:new SyncChoices());
        var form=new FolderSave(host,"p",[new("Archive",Synced,Dropbox)],question:question); await form.Preview(); Assert.True(form.Ready);
        Themed(theme,screen=>{
            var content=SaveBox(screen,form); screen.Picture(content,"Save-new-pair","Add Pair");
            foreach(var words in new[]{"/Other","Archive",form.Choices!.OneSideEffect}) Assert.Contains(Tree(content).OfType<TextBlock>(),text=>text.ActualWidth>0 && text.Text.Contains(words));
        });
    }

    /// <summary>The editor shows both sides, and a save in flight freezes every input.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Pair_editor_renders(string theme) {
        var (_,page)=await Open();
        Themed(theme,screen=>{
            var editor=screen.Editor(page); screen.Picture(editor,"Edit-pair","Dropbox"); Assert.Equal(page.AccountEditable,AccountBox(editor).IsEnabled);
            Assert.Equal(nameof(page.Editable),System.Windows.Data.BindingOperations.GetBinding(Tree(editor).OfType<TabControl>().First(),UIElement.IsEnabledProperty)?.Path.Path);
        });
    }

    /// <summary>Both trees open a filter with a way to clear it.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Folder_filters_render(string theme) {
        var (_,page)=await Open();
        Themed(theme,screen=>{
            var filters=Tree(screen.Editor(page)).OfType<FolderFilter>().ToArray(); Assert.Equal(2,filters.Length);
            foreach(var filter in filters) {
                filter.ShowSearch(); var popup=(FrameworkElement)filter.FilterPopup.Child;
                try { screen.Natural(popup); screen.Picture(popup,filter.DataContext==page.Folders.PcBrowser?"PC-filter":"Dropbox-filter","Clear"); }
                finally { filter.FilterPopup.IsOpen=false; }
            }
        });
    }

    /// <summary>The Dropbox window offers New folder for the selected folder.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Focused_Dropbox_window_renders(string theme) {
        var (_,page)=await Open();
        Themed(theme,screen=>{
            var focused=new DropboxFolderBrowserWindow(page); var panel=(FrameworkElement)focused.Content;
            screen.Layout(panel,(int)focused.Width,(int)focused.Height); screen.Picture(panel,"Focused-Dropbox","Dropbox");
            var folders=Tree(panel).OfType<TreeView>().Single();
            ((TreeViewItem)folders.ItemContainerGenerator.ContainerFromIndex(0)).IsSelected=true; panel.UpdateLayout();
            var create=Tree(panel).OfType<Button>().Single(b=>b.Command==page.Folders.Browser!.NewFolder);
            Assert.True(create.IsEnabled); Assert.Same(folders.SelectedItem,create.CommandParameter);
            screen.Picture(panel,"Focused-Dropbox-selected","Dropbox"); focused.Close();
        });
    }

    /// <summary>The menu of a row in the folder trees names this device.</summary>
    [Fact]
    public async Task Tree_row_menu_names_the_device() {
        var (_,page)=await Open();
        Themed("Light",screen=>{
            var editor=screen.Editor(page); page.Folders.RemoteTree.Single().OpenChildren().GetAwaiter().GetResult(); editor.UpdateLayout();
            Assert.Contains(Tree(editor).OfType<OverflowMenuButton>().SelectMany(button=>button.ContextMenu!.Items.OfType<WorkspaceMenuItem>()),item=>Equals(item.Header,"Keep on This PC"));
        });
    }

    /// <summary>A folder being named shows its name box in the tree of its own side.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Folder_name_boxes_render(string theme) {
        var (_,page)=await Open();
        Themed(theme,screen=>{
            var editor=screen.Editor(page);
            foreach(var (root,picture) in new[]{(page.Folders.LocalTree.First(),"PC-rename"),(page.Folders.RemoteTree.Single(),"Dropbox-rename")}) {
                root.OpenChildren().GetAwaiter().GetResult(); var child=root.Nodes.OfType<FolderNode>().First(n=>!n.IsFile);
                child.Edit=new FolderNameEdit(child,_=>Task.CompletedTask); editor.UpdateLayout();
                Assert.Contains(Tree(editor).OfType<InlineNameBox>(),box=>box.Visibility==Visibility.Visible && box.Text==child.Name);
                screen.Picture(editor,picture,"Dropbox"); child.Edit.Cancel.Execute(null);
            }
        });
    }

    /// <summary>A new pair uses the same editor, with its account to choose and its name only on the card.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task New_pair_editor_renders(string theme) {
        var (_,page)=await Open();
        Themed(theme,screen=>{
            var editor=screen.Editor(page); page.Add.ExecuteAsync().GetAwaiter().GetResult(); editor.UpdateLayout(); screen.Picture(editor,"Add-pair","Dropbox");
            Assert.True(AccountBox(editor).IsEnabled); Assert.Equal(page.Account,AccountBox(editor).SelectedValue);
            Assert.Equal(4,Tree(editor).OfType<TabItem>().Count(tab=>tab.Visibility==Visibility.Visible)); Assert.Equal(2,Tree(editor).OfType<TreeView>().Count());
            Assert.DoesNotContain(Tree(editor).OfType<TextBox>(),box=>box.Text==page.NameDraft); Assert.DoesNotContain(Tree(editor).OfType<TextBlock>(),text=>text.Visibility==Visibility.Visible && text.Text.Contains(page.NameDraft));
        });
    }

    /// <summary>The editor's account list and the page's account list both connect an account without changing the selection.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Account_menus_render_and_connect(string theme) {
        var (host,page)=await Open();
        Themed(theme,screen=>{
            var editor=screen.Editor(page); page.Add.ExecuteAsync().GetAwaiter().GetResult(); editor.UpdateLayout();
            AccountMenu(AccountBox(editor),"Pair-account-switcher",page.ConnectAccount,page.Accounts.ConnectGoogle,()=>page.Accounts.Ids.Count());
            using var shell=new ShellViewModel(TestHost.CreateHost(),new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host);
            shell.Accounts.LoadAccounts().GetAwaiter().GetResult();
            var pairs=new PairsView {DataContext=page}; screen.Layout(pairs,860,620);
            var header=Tree(pairs).OfType<PageHeader>().First(); header.Account.DataContext=shell;
            AccountMenu(header.Account,"Pairs-page-account-switcher",shell.ConnectAccount,shell.Accounts.ConnectGoogle,()=>shell.Accounts.Ids.Count());
            void AccountMenu(ComboBox box,string name,System.Windows.Input.ICommand command,System.Windows.Input.ICommand google,Func<int> accounts) {
                box.IsDropDownOpen=true; box.UpdateLayout();
                try {
                    var menu=(FrameworkElement)((System.Windows.Controls.Primitives.Popup)box.Template.FindName("PART_Popup",box)).Child; screen.Natural(menu);
                    var actions=Tree(menu).OfType<AccountConnectButton>().ToArray(); Assert.Equal(2,actions.Length);
                    var action=actions.Single(b=>Equals(System.Windows.Automation.AutomationProperties.GetName(b),"Add Account"));
                    var drive=actions.Single(b=>Equals(b.Content,"Connect Google Drive"));
                    Assert.Same(command,action.Command); Assert.Same(google,drive.Command); Assert.True(action.IsEnabled); Assert.True(drive.IsEnabled); screen.Picture(menu,name,"Add Account");
                    var selected=box.SelectedValue; var before=accounts();
                    var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(action);
                    ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
                    box.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    Assert.False(box.IsDropDownOpen); Assert.Equal(selected,box.SelectedValue); Assert.Equal(before+1,accounts());
                } finally { box.IsDropDownOpen=false; }
            }
        });
    }

    /// <summary>The Notices page shows a folder notice's details and a list filtered by reason.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Folder_notices_render(string theme) {
        var (host,_)=await Open();
        host.Items("p").Add((new ItemInfo("Photos",Text:"Photos is on this PC while the item is set to Only in Dropbox. Sync Shark is not syncing it.",Code:nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedOnPc),Actions:["syncAgain","keepNotSynced","mute"]),false));
        var notices=new NoticesViewModel(host,new RecordingDialogService(), new RecordingExternalActions()); notices.Refresh(); await notices.Load; notices.Detail=Assert.Single(notices.ActivityRows);
        const string reason="Windows cannot use this name. Rename it to sync it.";
        foreach(var path in new[]{"Photos/Spring/example?.txt","Photos/Winter/report?.txt"}) host.Items("p").Add((new(path,nameof(global::SyncShark.Core.Contracts.TextKey.FailNameForbidden),reason,Actions:["rename","swap","keepDropboxOnly","ignore","mute"]),false));
        notices.Refresh(); await notices.Load;
        notices.Choices.Reasons.Single(c=>c.Label=="Invalid name (2)").Selected=true; await notices.Load;
        Themed(theme,screen=>{
            var view=new NoticesView {DataContext=notices}; screen.Layout(view,860,440); screen.Picture(view,"Notice","Photos");
            screen.Layout(view,860,520); screen.Picture(view,"FilteredNotices","example?.txt");
        });
    }

    private void Themed(string theme,Action<Screen> show) => wpf.Run(theme,app=>show(new(app,theme)));

    // The words that one row of the Save box draws.
    private static IEnumerable<string> Drawn(FrameworkElement content,FolderChangeRow row) =>
        Tree(Tree(content).OfType<ListBox>().Single().ItemContainerGenerator.ContainerFromItem(row)).OfType<TextBlock>().Where(text=>text.ActualWidth>0).Select(text=>text.Text);

    // The Save box's content, laid out without opening its window.
    private static FrameworkElement SaveBox(Screen screen,FolderSave form) {
        var window=new FolderSaveWindow {DataContext=form}; var content=(FrameworkElement)window.Content; window.Content=null; content.DataContext=form;
        screen.Layout(content,540,560); window.Close(); return content;
    }

    private static ComboBox AccountBox(FrameworkElement editor) => Tree(editor).OfType<ComboBox>().Single(box=>System.Windows.Automation.AutomationProperties.GetName(box)=="Account");

    private sealed record Screen(Application App,string Theme) {
        internal void Layout(FrameworkElement view,int width,int height) {
            if(view is Control control) {control.Background=(Brush)App.FindResource("Canvas"); control.Foreground=(Brush)App.FindResource("Ink");}
            view.Width=width; view.Height=height; view.Measure(new(width,height)); view.Arrange(new(0,0,width,height)); view.UpdateLayout();
        }
        internal void Natural(FrameworkElement view) { view.Measure(new(double.PositiveInfinity,double.PositiveInfinity)); Layout(view,(int)Math.Ceiling(view.DesiredSize.Width),(int)Math.Ceiling(view.DesiredSize.Height)); }
        internal PairEditor Editor(PairsViewModel page) { var editor=new PairEditor {DataContext=page}; Layout(editor,760,540); return editor; }
        internal void Picture(FrameworkElement view,string name,string expected) {
            Assert.Contains(Tree(view).OfType<TextBlock>(),text=>text.Visibility==Visibility.Visible && text.Text.Contains(expected));
            PictureFile(view,name,Theme);
        }
    }

    internal static void PictureFile(FrameworkElement view,string name,string theme) {
        if(Environment.GetEnvironmentVariable("SYNC_SHARK_FOLDER_SCREENSHOTS") is not {} destination) return;
        WpfPng.Save(view, (int)view.ActualWidth, (int)view.ActualHeight, destination, $"{name}-{theme}.png");
    }
    private static IEnumerable<DependencyObject> Tree(DependencyObject parent) {
        yield return parent;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) foreach(var node in Tree(VisualTreeHelper.GetChild(parent,i))) yield return node;
    }
}
