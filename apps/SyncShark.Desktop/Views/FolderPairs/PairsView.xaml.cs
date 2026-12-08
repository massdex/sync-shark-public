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
    private void NameKey(object sender,System.Windows.Input.KeyEventArgs e) {
        if(DataContext is not PairsViewModel page) return;
        if(e.Key==System.Windows.Input.Key.Enter) { page.Rename.Execute(null); e.Handled=true; }
        else if(e.Key==System.Windows.Input.Key.Escape) { page.CancelRename.Execute(null); e.Handled=true; }
    }
    private void NameDone(object sender,System.Windows.Input.KeyboardFocusChangedEventArgs e) { if(DataContext is PairsViewModel {Renaming:true} page) page.Rename.Execute(null); }
    private void NameShown(object sender,DependencyPropertyChangedEventArgs e) { if(e.NewValue is true && sender is TextBox box) { box.Focus(); box.SelectAll(); } }
    private async void TogglePause(object sender, RoutedEventArgs e) {
        if(DataContext is PairsViewModel vm && sender is CheckBox {DataContext:PairInfo pair} box) {
            await vm.TogglePause.ExecuteAsync(pair);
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
        ? new { IsPairHeader=true, Title=row.Definition.Name, OpenPathCommand=values.Length>2 && values[2] is Presentation.AsyncRelayCommand rename ? new Presentation.AsyncRelayCommand(_=>rename.ExecuteAsync(row)) : null, IconName="computer", SecondIconName="dropbox", Subtitle=row.Definition.LocalRoot+Environment.NewLine+Text.DesktopText.Format("PairAccountFormat",row.Definition.RemoteRoot,Text.DesktopText.AccountLabel(values[1] as IReadOnlyDictionary<string,string>,row.Definition.ConnectionId)) } : DependencyProperty.UnsetValue;
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
