using System.Windows;
namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

public partial class FolderSaveWindow : Window
{
    public FolderSaveWindow() => InitializeComponent();
    private void Confirm(object sender,RoutedEventArgs e) => DialogResult=true;
}
