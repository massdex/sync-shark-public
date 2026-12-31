using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>The open pair's tabs: folders, storage, exclusions and settings.</summary>
public partial class PairEditor : UserControl
{
    public PairEditor() => InitializeComponent();
    private void StorageChanged(object sender, System.Windows.Data.DataTransferEventArgs e) {
        if(sender is TabItem { IsSelected: true, Visibility: Visibility.Collapsed }) FolderTab.IsSelected=true;
    }
    private void ScrollPairList(object sender,System.Windows.Input.MouseWheelEventArgs e) {
        // Leave the wheel with the tree while it can scroll in this direction; otherwise scroll the pair list.
        for(var node=e.OriginalSource as DependencyObject; node!=null && node!=sender;
            node=node is FrameworkContentElement content ? content.Parent : System.Windows.Media.VisualTreeHelper.GetParent(node))
            if(node is ScrollViewer scroll && (e.Delta<0 ? scroll.VerticalOffset<scroll.ScrollableHeight : scroll.VerticalOffset>0)) return;
        e.Handled=true;
        ((UIElement)sender).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta) { RoutedEvent=MouseWheelEvent });
    }
    private async void BrowseDropbox(object sender,RoutedEventArgs e) {
        if (DataContext is not PairsViewModel page) return;
        if (!page.Folders.OnlineOnly)
        {
            page.Folders.BrowseDrive();
            return;
        }
        if (page.Folders.Browser is not { } browser) return;
        await page.LoadExclusions();
        if(page.Folders.Browser==browser) new DropboxFolderBrowserWindow(page) {Owner=Window.GetWindow(this)}.ShowDialog();
    }
}
