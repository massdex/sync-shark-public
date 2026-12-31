using System.Windows.Controls;
namespace Massdex.SyncShark.Desktop.Views.Settings;
/// <summary>Displays the preferences, the account drives and the About tab.</summary>
public partial class SettingsView : UserControl {
    /// <summary>Loads the XAML layout and bindings for this view.</summary>
    public SettingsView() => InitializeComponent();
    private void GeneralLoaded(object sender,System.Windows.RoutedEventArgs e) {
        if (DataContext is ViewModels.Settings.SettingsViewModel settings) settings.Approval.Action.Execute(null);
    }
    private ViewModels.Settings.RecoveryBins? bins; // The view has lost its data when it learns that it was left.
    private void BinShown(object sender, System.Windows.DependencyPropertyChangedEventArgs e) {
        bins = (DataContext as ViewModels.Settings.SettingsViewModel)?.Bins ?? bins;
        bins?.Show((bool)e.NewValue);
    }
    private void DeviceNameLostFocus(object sender, System.Windows.RoutedEventArgs e) {
        if (DataContext is ViewModels.Settings.SettingsViewModel settings) settings.CommitDeviceName();
    }
    private void DriveSettingsLoaded(object sender,System.Windows.RoutedEventArgs e) {
        if (((System.Windows.FrameworkElement)sender).DataContext is ViewModels.Settings.DriveSettings drives) drives.Refresh.Execute(e);
    }
}
