using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Shared;
using static Massdex.SyncShark.Desktop.Tests.Views.XamlSmokeTests;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Exercises the real create button while its selected parent is being listed.</summary>
[Collection(nameof(WpfCollection))]
public sealed class NewFolderTests(WpfTestApp wpf)
{
    /// <summary>The same root stays selected through loading; one click opens the new folder for editing.</summary>
    [Theory, InlineData("PcFolders","Light"), InlineData("PcFolders","Dark"), InlineData("Folders","Light"), InlineData("Folders","Dark"), InlineData("Focused","Light"), InlineData("Focused","Dark"), InlineData("Scrolled","Light"), InlineData("Scrolled","Dark")]
    public void Selected_loading_root_enables_create_and_reveals_its_editor(string screen,string theme) => wpf.Run(app=>{
        var held=new TaskCompletionSource<ApiResult>();
        var children=Enumerable.Range(1,80).Select(i=>new FolderChild($"Folder {i}",true)).ToArray();
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/","account");
        var host=new PairsViewModelTests.SelectionHost(pair.Definition,ApiResult.Ok,ApiResult.Ok) {ChildReply=()=>held.Task};
        var external=new RecordingExternalActions(); var page=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        var resources=app.Resources.MergedDictionaries; var before=resources[0];
        var window=screen is "Focused" or "Scrolled" ? new DropboxFolderBrowserWindow(page) : new Window {Content=new PairsView {DataContext=page},Width=860,Height=620};
        var view=(FrameworkElement)window.Content; window.ShowActivated=false; window.ShowInTaskbar=false;
        try {
            resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            window.Background=(System.Windows.Media.Brush)app.FindResource("Canvas"); if(view is Control surface) surface.Background=window.Background;
            window.Show(); window.UpdateLayout();
            var tree=FindVisualChildren<TreeView>(view).Single(t=>t.Name==(screen is "Focused" or "Scrolled"?"Folders":screen));
            var browser=(screen=="PcFolders"?page.PcBrowser:page.Browser)!; var root=browser.Roots.First();
            var branch=(TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(root);
            var create=FindVisualChildren<Button>(view).Single(b=>b.Command==browser.NewFolder);
            root.Expanded=true; branch.IsSelected=true; window.UpdateLayout();
            Assert.True(root.Loading); Assert.Same(root,create.CommandParameter); Assert.False(create.IsEnabled);
            held.SetResult(new(ApiResult.Ok,children)); Drain();
            Assert.False(root.Loading); Assert.True(create.IsEnabled); Assert.Equal(0,host.CreateCount);
            if(screen=="Scrolled") {
                var nested=root.Nodes.OfType<FolderNode>().First();
                ((TreeViewItem)branch.ItemContainerGenerator.ContainerFromItem(nested)).IsSelected=true; root=nested;
                FindVisualChildren<ScrollViewer>(tree).Single().ScrollToBottom(); Drain();
                Assert.Same(root,tree.SelectedItem); Assert.True(FindVisualChildren<ScrollViewer>(tree).Single().VerticalOffset>0);
            }
            host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,host.Created==null ? children : children.Append(new FolderChild(host.Created,true)).ToArray()));
            ((IInvokeProvider)new ButtonAutomationPeer(create).GetPattern(PatternInterface.Invoke)!).Invoke(); Drain();
            Assert.Equal(1,host.CreateCount); Assert.Null(browser.ErrorMessage);
            var child=Assert.Single(root.Nodes,n=>n?.Name==host.Created)!; Assert.NotNull(child.Edit);
            FolderChangesRenderTests.PictureFile(view,$"New-folder-{screen}",theme);
            Assert.Same(child,tree.SelectedItem);
            var row=Assert.Single(FindVisualChildren<TreeViewItem>(tree),r=>r.Header==child);
            var box=Assert.Single(FindVisualChildren<InlineNameBox>(row));
            Assert.True(box.IsVisible); Assert.Equal(child.Name,box.SelectedText);
            Assert.Same(box,System.Windows.Input.FocusManager.GetFocusedElement(window));
            for(DependencyObject? parent=box; parent!=null; parent=System.Windows.Media.VisualTreeHelper.GetParent(parent))
                if(parent is ScrollContentPresenter viewport)
                    // WPF lays out in device-independent pixels; compare at subpixel precision.
                    Assert.InRange(Math.Round(box.TranslatePoint(new Point(),viewport).Y,6),0,Math.Round(viewport.ActualHeight-box.ActualHeight,6));
        } finally { window.Close(); resources[0]=before; }
        void Drain(){window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);window.UpdateLayout();}
    });
}
