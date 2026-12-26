using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The focused Dropbox folder browser and the tree it shares with the pair editor.</summary>
[Collection(nameof(WpfCollection))]
public sealed class DropboxFolderBrowserTests(WpfTestApp wpf)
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
        var editor=new PairEditor {DataContext=page}; XamlSmokeTests.Layout(editor);
        var inline=FindVisualChildren<TreeView>(editor).Single(t=>t.Name=="Folders");
        Assert.DoesNotContain(FindVisualChildren<TextBox>(editor),b=>b.Name is "SearchBox" or "ChildNameBox");
        Assert.Equal(2,FindVisualChildren<FolderFilter>(editor).Count());
        Assert.Contains(FindVisualChildren<Button>(editor),b=>b.Command==page.Folders.Browser!.NewFolder);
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
        Assert.Equal(save?root.Address:first.Address,page.Editing!.RemoteRoot);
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
            var match=Assert.Single(page.Folders.Browser!.Roots); Assert.Equal("Documents",match.Name); window.UpdateLayout();
            var tree=Assert.Single(FindVisualChildren<TreeView>(window)); ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(match)).IsSelected=true;
            var create=FindVisualChildren<Button>(window).Single(b=>b.Command==page.Folders.Browser.NewFolder);
            Assert.Same(match,create.CommandParameter); Assert.True(create.IsEnabled); Assert.True(window.IsVisible);
        } finally { window.Close(); }
        static void Enter(TextBox box) => box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(box),0,System.Windows.Input.Key.Enter) {RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent});
    });

    /// <summary>A folder that cannot be listed can be tried again in its place.</summary>
    [Fact]
    public void A_Dropbox_folder_browser_node_that_fails_to_list_offers_its_inline_Retry() => wpf.Run(_ =>
    {
        var host = ReviewRegressionTests.Host(); var external = new RecordingExternalActions();
        var page = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        page.SelectPair("sample"); page.Account="missing-account";
        var browser=page.Folders.Browser!;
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
}
