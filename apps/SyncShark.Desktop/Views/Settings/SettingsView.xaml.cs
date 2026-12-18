using System.Windows.Controls;
namespace Massdex.SyncShark.Desktop.Views.Settings;
/// <summary>Displays the local theme picker.</summary>
public partial class SettingsView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public SettingsView() => InitializeComponent();
    private void DriveSettingsLoaded(object sender,System.Windows.RoutedEventArgs e) {
        if (((System.Windows.FrameworkElement)sender).DataContext is ViewModels.Settings.DriveSettings drives) drives.Refresh.Execute(null);
    }
}
