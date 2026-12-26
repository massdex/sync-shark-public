using System.Windows;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>The Dropbox tree in its own window; closing it without Save restores the ticks it opened with.</summary>
public partial class DropboxFolderBrowserWindow : Window
{
    internal DropboxFolderBrowserWindow(PairsViewModel page) {
        InitializeComponent(); Footer.CancelButton.IsDefault=false; DataContext=page;
        var undo=page.Folders.UndoFocusedTicks(); Closed+=(_,_)=>{ if(DialogResult!=true) undo(); };
        page.Folders.RemoteTree[0].Expanded=true;
    }
}
