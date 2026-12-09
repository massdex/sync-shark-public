using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

public partial class PairEditor : UserControl
{
    public PairEditor() => InitializeComponent();
    private void ScrollPairList(object sender,System.Windows.Input.MouseWheelEventArgs e) {
        // Start the bubbling event above both inline TreeViews; let the list apply system wheel settings.
        e.Handled=true;
        ((UIElement)sender).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta) { RoutedEvent=MouseWheelEvent });
    }
    private void BrowseDropbox(object sender,RoutedEventArgs e) {
        if(DataContext is not PairsViewModel page || page.Browser() is not {} browser) return;
        using(browser) {
            var window=new DropboxFolderBrowserWindow(browser) {Owner=Window.GetWindow(this)};
            if(window.ShowDialog()==true && window.Selected is {} node) page.ChooseRemote(browser,node);
        }
    }
}
