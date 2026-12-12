using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Views.Shared;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>Shared folder tree actions for the inline and focused explorers.</summary>
public partial class FolderTree : ResourceDictionary
{
    /// <summary>Loads the shared templates and event handlers.</summary>
    public FolderTree() => InitializeComponent();

    private void CreatingFolder(object sender,RoutedEventArgs e) {
        var button=(Button)sender;
        if(button.DataContext is not FolderTreeBrowser browser || button.CommandTarget is not TreeView {SelectedItem:FolderNode selected} tree) return;
        // The inline and focused windows share the browser, but only the clicked tree should scroll.
        browser.RevealCreated=child=>tree.Dispatcher.InvokeAsync(()=>{
            if(child.Edit==null || !tree.IsVisible) return;
            var path=new Stack<FolderNode>();
            if(!FindParent(browser.Roots)) return;
            ItemsControl owner=tree;
            foreach(var item in path.Append(child)) {
                owner.UpdateLayout();
                var index=owner.Items.IndexOf(item);
                if(index<0 || ItemsPanel(owner) is not {} panel) return;
                panel.BringIndexIntoViewPublic(index); tree.UpdateLayout();
                if(owner.ItemContainerGenerator.ContainerFromIndex(index) is not TreeViewItem container) return;
                owner=container;
            }
            var row=(TreeViewItem)owner;
            var parent=ItemsControl.ItemsControlFromItemContainer(row);
            row.IsSelected=true;
            // Scrolling and selecting can recycle the editor again before the layout pass ends.
            tree.Dispatcher.InvokeAsync(()=>{
                if(child.Edit==null || !tree.IsVisible || parent.ItemContainerGenerator.ContainerFromItem(child) is not TreeViewItem current) return;
                if(current.Template.FindName("PART_Header",current) is ContentPresenter header && header.ContentTemplate?.FindName("EditName",header) is InlineNameBox box) {
                    box.BringIntoView(); FocusManager.SetFocusedElement(FocusManager.GetFocusScope(box),box); box.FocusName();
                }
            },DispatcherPriority.ContextIdle);

            bool FindParent(IEnumerable<FolderNode?> nodes) {
                foreach(var node in nodes) if(node!=null && (node==selected || node.Expanded && FindParent(node.Nodes))) {
                    path.Push(node); return true;
                }
                return false;
            }
        },DispatcherPriority.Input);
    }

    private static VirtualizingPanel? ItemsPanel(DependencyObject node) {
        if(node is VirtualizingPanel panel) return panel;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if(ItemsPanel(VisualTreeHelper.GetChild(node,i)) is {} found) return found;
        return null;
    }
}
