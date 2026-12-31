using System.Windows.Controls;
using System.Windows.Input;

namespace Massdex.SyncShark.Desktop.Views.Connections;

/// <summary>Browse the folders of one Google Drive account by ID.</summary>
public partial class DriveFolderChooser : UserControl
{
    /// <summary>Loads the folder list and its navigation commands.</summary>
    public DriveFolderChooser() => InitializeComponent();

    // Back and Open can disable themselves as soon as the folder changes.
    private void FocusRefresh(object sender, System.Windows.RoutedEventArgs e) => RefreshFolders.Focus();

    // Enter or a double click on a row; the scroll bar lies in the list too.
    private void OpenRow(object sender, System.Windows.RoutedEventArgs e)
    {
        if (e is not (KeyEventArgs { Key: Key.Enter } or MouseButtonEventArgs { ChangedButton: MouseButton.Left })) return;
        if (ItemsControl.ContainerFromElement(FolderRows, (System.Windows.DependencyObject)e.OriginalSource) == null) return;
        e.Handled = true;
        RefreshFolders.Focus();
        ((ViewModels.Connections.DriveFolderPicker)DataContext).Open.Execute(null);
    }

    private void ShowPicker(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is StackPanel { DataContext: ViewModels.Connections.DriveFolderPicker } panel) panel.BringIntoView();
    }
}
