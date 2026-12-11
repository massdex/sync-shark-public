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

    private void SelectRow(object sender,RoutedEventArgs e) => ((TreeView)sender).Tag=e.OriginalSource;

    private void CreatingFolder(object sender,RoutedEventArgs e) {
        var button=(Button)sender;
        if(button.DataContext is not FolderTreeBrowser browser || button.CommandTarget is not TreeView {Tag:TreeViewItem parent}) return;
        // The inline and focused windows share the browser, but only the clicked tree should scroll.
        browser.RevealCreated=child=>parent.Dispatcher.InvokeAsync(()=>{
            if(child.Edit==null || !parent.IsVisible) return;
            parent.UpdateLayout();
            if(parent.Template.FindName("ItemsHost",parent) is not ItemsPresenter host || VisualTreeHelper.GetChildrenCount(host)==0) return;
            var index=parent.Items.IndexOf(child);
            if(index<0) return;
            ((VirtualizingPanel)VisualTreeHelper.GetChild(host,0)).BringIndexIntoViewPublic(index);
            if(parent.ItemContainerGenerator.ContainerFromIndex(index) is not TreeViewItem row) return;
            row.IsSelected=true; row.UpdateLayout();
            if(row.Template.FindName("PART_Header",row) is ContentPresenter header && header.ContentTemplate?.FindName("EditName",header) is InlineNameBox box) {
                box.BringIntoView(); FocusManager.SetFocusedElement(FocusManager.GetFocusScope(box),box); box.FocusName();
            }
        },DispatcherPriority.Input);
    }
}
