using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>Routes card actions through the selected pair and its draft guard.</summary>
public partial class PairsView : UserControl
{
    /// <summary>Loads the pair list and editor.</summary>
    public PairsView() => InitializeComponent();

    private async void ToggleHeader(object sender,RoutedEventArgs e) {
        if(DataContext is PairsViewModel page && sender is Button {DataContext:PairInfo row})
            await page.SelectAsync(page.Selected?.Definition.Id==row.Definition.Id ? null : row);
    }
    private async void StartRename(object sender,RoutedEventArgs e) {
        if(DataContext is PairsViewModel page && sender is MenuItem {CommandParameter:PairInfo pair} && await page.SelectAsync(pair)) page.Renaming=true;
    }
    private void PopOut(object sender,RoutedEventArgs e) {
        if(sender is not Button {Tag:FolderNode[] roots} || roots.Length==0) return;
        new Window {Owner=Window.GetWindow(this),Title=roots[0].Name,WindowState=WindowState.Maximized,
            Content=new ContentControl {Content=roots,ContentTemplate=(DataTemplate)FindResource("PairFolderTree")} }.ShowDialog();
    }
    private async void SetLive(object sender, RoutedEventArgs e) {
        if(DataContext is PairsViewModel vm && sender is CheckBox {DataContext:PairInfo pair} box) {
            await vm.Live.ExecuteAsync(pair);
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
        }
    }
    private async void OpenActions(object sender, RoutedEventArgs e) {
        if (e is ContextMenuEventArgs) e.Handled = true;
        if(DataContext is PairsViewModel vm && sender is Button {DataContext:PairInfo pair,ContextMenu:{} menu} button && await vm.SelectAsync(pair)) {
            menu.DataContext=vm; menu.PlacementTarget=button;
            void Target(ItemCollection items) {
                foreach(var item in items.OfType<MenuItem>()) {
                    item.CommandParameter=item.Tag switch { "duplicate" => pair.Definition, "halfHour" or "tomorrow" or "indefinite" => (pair,item.Tag as string), _ => (object)pair };
                    Target(item.Items);
                }
            }
            Target(menu.Items); menu.IsOpen=true;
        }
    }
}

/// <summary>Projects the pair snapshot into the shared row's display fields.</summary>
public sealed class PairHeaderConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture) => value is PairInfo row
        ? new { Title=row.Definition.Name, IconName="computer", SecondIconName="dropbox", Subtitle=row.Definition.LocalRoot+Environment.NewLine+row.Definition.RemoteRoot,
            TimeText=Massdex.SyncShark.Desktop.Text.DesktopText.Get(row.Definition.LastError!=null?"NeedsAttentionTab":row.Definition.Rules.Paused?"Paused":row.Definition.Enabled?"ReadyLabel":"NotRunningLabel") } : DependencyProperty.UnsetValue;
    public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
