using System.Windows;
namespace Massdex.SyncShark.Desktop.Views.Notices;

public partial class RenameWindow : Window
{
    public RenameWindow() => InitializeComponent();
    private void Confirm(object sender,RoutedEventArgs e) => DialogResult=true;
}
