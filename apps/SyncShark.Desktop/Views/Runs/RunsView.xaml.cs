using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.ViewModels.Settings;

namespace Massdex.SyncShark.Desktop.Views.Runs;

public partial class RunsView : UserControl
{
    public RunsView() => InitializeComponent();

    private void FocusDetails(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key!=System.Windows.Input.Key.F6 || !Panel.IsVisible)return;
        e.Handled=Panel.IsKeyboardFocusWithin ? HistoryList.Focus() : Panel.Focus();
    }

    private void ConnectShell(object sender,RoutedEventArgs args)
    {
        if(Window.GetWindow(this)?.DataContext is not ShellViewModel shell || DataContext is not RunsViewModel history)return;
        history.OpenPair=id=>{shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.PairsPage);shell.PairsPage.SelectPair(id);};
        var settings=shell.Navigation.Select(n=>n.ViewModel).OfType<SettingsViewModel>().FirstOrDefault();
        DetailMode.Visibility=settings==null?Visibility.Collapsed:Visibility.Visible;
        if(settings!=null)DetailMode.SetBinding(ToggleButton.IsCheckedProperty,new Binding(nameof(settings.DetailedActivity)){Source=settings,Mode=BindingMode.TwoWay});
    }
}
