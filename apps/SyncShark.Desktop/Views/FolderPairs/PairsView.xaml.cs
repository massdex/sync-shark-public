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
    private void ScrollPairList(object sender,System.Windows.Input.MouseWheelEventArgs e) {
        // Start the bubbling event above both inline TreeViews; let the list apply system wheel settings.
        e.Handled=true;
        ((UIElement)sender).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta) { RoutedEvent=MouseWheelEvent });
    }
    private void BrowseDropbox(object sender,RoutedEventArgs e) {
        if(sender is Button {DataContext:PairsViewModel page} && page.Selected is {} pair && page.Browser() is {} browser) {
            using(browser) { var window=new DropboxFolderBrowserWindow(browser) {Owner=Window.GetWindow(this)}; if(window.ShowDialog()==true && page.Selected?.Definition.Id==pair.Definition.Id && window.Selected is {} node) page.PathText=node.RelativePath; }
        }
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
                    item.CommandParameter=item.Tag switch { "duplicate" => pair.Definition, string duration => (pair,duration), _ => (object)pair };
                    Target(item.Items);
                }
            }
            Target(menu.Items); menu.IsOpen=true;
        }
    }
}

/// <summary>Projects the pair snapshot into the shared row's display fields.</summary>
public sealed class PairHeaderConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,System.Globalization.CultureInfo culture) => values[0] is PairInfo row
        ? new { IsPairHeader=true, Title=row.Definition.Name, IconName="computer", SecondIconName="dropbox", Subtitle=row.Definition.LocalRoot+Environment.NewLine+Text.DesktopText.Format("PairAccountFormat",row.Definition.RemoteRoot,Text.DesktopText.AccountLabel(values[1] as IReadOnlyDictionary<string,string>,row.Definition.ConnectionId)) } : DependencyProperty.UnsetValue;
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
