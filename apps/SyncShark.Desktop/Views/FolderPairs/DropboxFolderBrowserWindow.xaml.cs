using System.Windows;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

public partial class DropboxFolderBrowserWindow : Window
{
    internal DropboxFolderBrowserWindow(DropboxFolderBrowser browser){InitializeComponent();DataContext=browser;browser.Roots[0].Expanded=true;}
    internal FolderNode? Selected=>Folders.SelectedItem as FolderNode;
    private void Choose(object sender,RoutedEventArgs e){if(Selected!=null)DialogResult=true;}
    private async void Refresh(object sender,RoutedEventArgs e){if(DataContext is DropboxFolderBrowser browser){if(browser.Search.Trim().Length==0)await (Selected??browser.Roots[0]).Load.ExecuteAsync();else await browser.Find();}}
}
