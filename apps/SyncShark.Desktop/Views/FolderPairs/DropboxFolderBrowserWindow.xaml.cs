using System.Windows;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

public partial class DropboxFolderBrowserWindow : Window
{
    internal DropboxFolderBrowserWindow(PairsViewModel page) {
        InitializeComponent(); Footer.CancelButton.IsDefault=false; DataContext=page;
        var undo=page.UndoFocusedTicks(); Closed+=(_,_)=>{ if(DialogResult!=true) undo(); };
        page.RemoteTree[0].Expanded=true;
    }
}
