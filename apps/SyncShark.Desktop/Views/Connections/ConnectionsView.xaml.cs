using System.Windows.Controls;
namespace Massdex.SyncShark.Desktop.Views.Connections;
/// <summary>Shows referenced connections and account actions.</summary>
public partial class ConnectionsView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public ConnectionsView() => InitializeComponent();
    // Back and Open can disable themselves as soon as the folder changes.
    private void FocusRefresh(object sender, System.Windows.RoutedEventArgs e) {
        if (sender is Button { Tag: Button refresh }) refresh.Focus();
    }
    private void ShowPicker(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is StackPanel { DataContext: ViewModels.Connections.DriveFolderPicker } panel) panel.BringIntoView();
    }
}
