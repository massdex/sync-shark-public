using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Notices;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class FolderChangesRenderTests(WpfTestApp wpf)
{
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Folder_surfaces_render_in_both_themes(string theme) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account");
        var host=new ReleasedCommandHost([pair]); var external=new RecordingExternalActions(); var dialogs=new RecordingDialogService();
        await host.Call("pair.setExclusion",new SetExclusion("p",[new("Photos","both",null,null)],false));
        var vm=new PairsViewModel(host,dialogs,external,new(host,external)); await vm.LoadExclusions();
        var form=new FolderSave(host,"p",[new("Photos",Both,Synced),new("Archive",Synced,Dropbox)]); await form.Preview(); Assert.True(form.Ready);
        var notice=new ItemInfo("Photos",Text:"Photos is on this PC while the folder is set to Only in Dropbox. Sync Shark is not syncing it.",Code:nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedOnPc),Actions:["retry","ignore"]);
        host.Items("p").Add((notice,false)); var notices=new NoticesViewModel(host,dialogs); notices.Refresh(); await notices.Load; notices.Row=notice;
        const string reason="Windows cannot use this name. Rename it in Dropbox to sync it.";
        foreach (var path in new[] { "Photos/Spring/example?.txt", "Photos/Winter/report?.txt" })
            host.Items("p").Add((new(path, Text:reason, Actions:["retry","ignore"]),false));
        notices.Refresh(); await notices.Load;
        notices.Choices.Reasons.Single(c=>c.Label.StartsWith(reason,StringComparison.Ordinal)).Selected=true; await notices.Load;
        wpf.Run(app=>{
            var resources=app.Resources.MergedDictionaries; var before=resources[0];
            resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            try {
                var pairs=new PairsView {DataContext=vm}; Layout(pairs,860,620); var tabs=Tree(pairs).OfType<TabControl>().First(tab=>tab.ActualWidth>0); tabs.SelectedIndex=2; pairs.UpdateLayout();
                Picture(pairs,"Exclusions","Photos");
                Assert.Equal(ExpandedFolders(80),ExpandedFolders(815));
                var window=new FolderSaveWindow {DataContext=form}; var content=(FrameworkElement)window.Content; window.Content=null; content.DataContext=form;
                Layout(content,540,560); Picture(content,"Save","Confirm Folder Changes");
                Assert.True(form.Rows[0].ShowChoices); XamlSmokeTests.FirstSyncRendered(content,content.FindResource("StackedSettingRow")); // the Synced row offers both first-sync choices
                form.Rows[0].Outcome=Pc; content.UpdateLayout(); Picture(content,"Save-PC-only","Remove from Dropbox"); window.Close();
                var editor=new PairEditor {DataContext=vm}; Layout(editor,760,540); Picture(editor,"Edit-pair","Dropbox"); Assert.Equal(vm.AccountEditable,AccountBox().IsEnabled);
                Assert.Equal(nameof(vm.Editable),System.Windows.Data.BindingOperations.GetBinding(Tree(editor).OfType<TabControl>().First(),UIElement.IsEnabledProperty)?.Path.Path); // a save in flight freezes every editor input
                foreach(var filter in Tree(editor).OfType<Massdex.SyncShark.Desktop.Views.Shared.FolderFilter>()) {
                    filter.ShowSearch(); var popup=(FrameworkElement)filter.FilterPopup.Child;
                    try { popup.Measure(new(double.PositiveInfinity,double.PositiveInfinity)); Layout(popup,(int)Math.Ceiling(popup.DesiredSize.Width),(int)Math.Ceiling(popup.DesiredSize.Height)); Picture(popup,filter.DataContext==vm.PcBrowser?"PC-filter":"Dropbox-filter","Clear"); }
                    finally { filter.FilterPopup.IsOpen=false; }
                }
                var focused=new DropboxFolderBrowserWindow(vm); var panel=(FrameworkElement)focused.Content;
                Layout(panel,(int)focused.Width,(int)focused.Height); Picture(panel,"Focused-Dropbox","Dropbox");
                var folders=Tree(panel).OfType<TreeView>().Single();
                ((TreeViewItem)folders.ItemContainerGenerator.ContainerFromIndex(0)).IsSelected=true; panel.UpdateLayout();
                var create=Tree(panel).OfType<Button>().Single(b=>b.Command==vm.Browser!.NewFolder);
                Assert.True(create.IsEnabled); Assert.Same(folders.SelectedItem,create.CommandParameter);
                Picture(panel,"Focused-Dropbox-selected","Dropbox"); focused.Close();
                foreach(var (root,screen) in new[]{(vm.LocalTree.First(),"PC-rename"),(vm.RemoteTree.Single(),"Dropbox-rename")}) {
                    root.OpenChildren().GetAwaiter().GetResult(); var child=root.Nodes.OfType<FolderNode>().First(n=>!n.IsFile);
                    child.Edit=new FolderNameEdit(child,_=>Task.CompletedTask); editor.UpdateLayout();
                    Assert.Contains(Tree(editor).OfType<Massdex.SyncShark.Desktop.Views.Shared.InlineNameBox>(),box=>box.Visibility==Visibility.Visible && box.Text==child.Name);
                    Picture(editor,screen,"Dropbox"); child.Edit.Cancel.Execute(null);
                }
                vm.Add.ExecuteAsync().GetAwaiter().GetResult(); editor.UpdateLayout(); Picture(editor,"Add-pair","Dropbox"); Assert.True(AccountBox().IsEnabled); Assert.Equal(vm.Account,AccountBox().SelectedValue);
                Assert.Equal(4,Tree(editor).OfType<TabItem>().Count(tab=>tab.Visibility==Visibility.Visible)); Assert.Equal(2,Tree(editor).OfType<TreeView>().Count());
                Assert.DoesNotContain(Tree(editor).OfType<TextBox>(),box=>box.Text==vm.NameDraft); Assert.DoesNotContain(Tree(editor).OfType<TextBlock>(),text=>text.Visibility==Visibility.Visible && text.Text.Contains(vm.NameDraft));
                var shell=new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(TestHost.CreateHost(),new SynchronousDispatcher(),dialogs,external,host);
                AccountMenu(AccountBox(),"Pair-account-switcher",vm.ConnectAccount);
                shell.Accounts.LoadAccounts().GetAwaiter().GetResult();
                var header=Tree(pairs).OfType<Massdex.SyncShark.Desktop.Views.Shared.PageHeader>().First(); header.Account.DataContext=shell;
                AccountMenu(header.Account,"Pairs-page-account-switcher",shell.ConnectAccount);
                int[] ExpandedFolders(int count) {
                    var files=Enumerable.Range(1,count).Select(i=>new FolderChild($"File {i}.txt",false)).ToArray();
                    var listing=new ViewModels.FolderPairs.PairsViewModelTests.SelectionHost(pair.Definition with {RemoteRoot="/"},ApiResult.Ok,ApiResult.Ok) {
                        ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,files))
                    };
                    var page=new PairsViewModel(listing,dialogs,external,new(listing,external));
                    var expanded=new PairsView {DataContext=page}; Layout(expanded,860,620);
                    var trees=Tree(expanded).OfType<TreeView>().ToArray(); Assert.Equal(2,trees.Length);
                    return trees.Select(tree=>{
                        var root=Assert.IsType<FolderNode>(tree.Items[0]); root.OpenChildren().GetAwaiter().GetResult(); expanded.UpdateLayout();
                        Assert.Equal(count,root.Nodes.Length); Picture(expanded,$"Expanded-{tree.Name}",files[0].Name);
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
                        Console.WriteLine($"{tree.Name}: {realized}/{count} initially realized; last row reached");
                        root.Expanded=false; expanded.UpdateLayout(); return realized;
                    }).ToArray();
                }
                void AccountMenu(ComboBox box,string name,System.Windows.Input.ICommand command) {
                    box.IsDropDownOpen=true; box.UpdateLayout();
                    try {
                        var popup=(System.Windows.Controls.Primitives.Popup)box.Template.FindName("PART_Popup",box);
                        var menu=(FrameworkElement)popup.Child; menu.Measure(new(double.PositiveInfinity,double.PositiveInfinity));
                        Layout(menu,(int)Math.Ceiling(menu.DesiredSize.Width),(int)Math.Ceiling(menu.DesiredSize.Height));
                        var action=Assert.Single(Tree(menu).OfType<Massdex.SyncShark.Desktop.Presentation.AccountConnectButton>());
                        Assert.Same(command,action.Command); Assert.True(action.IsEnabled); Picture(menu,name,"Add account");
                        var selected=box.SelectedValue; var accounts=hostAccountCount();
                        var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(action);
                        ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
                        box.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        Assert.False(box.IsDropDownOpen); Assert.Equal(selected,box.SelectedValue);
                        Assert.Equal(accounts+1,hostAccountCount());
                    } finally { box.IsDropDownOpen=false; }
                    int hostAccountCount()=>box.DataContext==shell?shell.Accounts.Ids.Count():vm.Accounts.Ids.Count();
                }
                ComboBox AccountBox()=>Tree(editor).OfType<ComboBox>().Single(box=>System.Windows.Automation.AutomationProperties.GetName(box)=="Account");
                var view=new NoticesView {DataContext=notices}; Layout(view,860,440); Picture(view,"Notice","Photos");
                Layout(view,860,520); Picture(view,"FilteredNotices","example?.txt");
            } finally { resources[0]=before; }
            void Layout(FrameworkElement view,int width,int height) {
                if(view is Control control) {control.Background=(Brush)app.FindResource("Canvas"); control.Foreground=(Brush)app.FindResource("Ink");}
                view.Width=width; view.Height=height; view.Measure(new(width,height)); view.Arrange(new(0,0,width,height)); view.UpdateLayout();
            }
            void Picture(FrameworkElement view,string name,string expected) {
                Assert.Contains(Tree(view).OfType<TextBlock>(),text=>text.Visibility==Visibility.Visible && text.Text.Contains(expected));
                PictureFile(view,name,theme);
            }
        });
    }
    internal static void PictureFile(FrameworkElement view,string name,string theme) {
        if(Environment.GetEnvironmentVariable("SYNC_SHARK_FOLDER_SCREENSHOTS") is not {} destination) return;
        var bitmap=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32); bitmap.Render(view);
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var stream=File.Create(Path.Combine(destination,$"{name}-{theme}.png")); png.Save(stream);
    }
    private static IEnumerable<DependencyObject> Tree(DependencyObject parent) {
        yield return parent;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) foreach(var node in Tree(VisualTreeHelper.GetChild(parent,i))) yield return node;
    }
}
