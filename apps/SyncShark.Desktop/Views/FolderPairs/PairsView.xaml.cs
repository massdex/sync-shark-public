using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Views.FolderPairs;

/// <summary>Routes card menu actions through the selected pair and its draft guard; the card switch pauses its own pair directly.</summary>
public partial class PairsView : UserControl
{
    /// <summary>Loads the pair list and editor.</summary>
    public PairsView() => InitializeComponent();

    private async void ToggleHeader(object sender,RoutedEventArgs e) {
        if(DataContext is PairsViewModel page && sender is Button {DataContext:PairInfo row})
            await page.SelectAsync(page.Selected?.Definition.Id==row.Definition.Id ? null : row);
    }
    private async void TogglePause(object sender, RoutedEventArgs e) {
        if(DataContext is PairsViewModel vm && sender is CheckBox {DataContext:PairInfo pair} box) {
            await vm.TogglePause.ExecuteAsync(pair);
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
        }
    }
    private async void OpenActions(object sender, RoutedEventArgs e) {
        if (e is ContextMenuEventArgs) e.Handled = true;
        if(DataContext is PairsViewModel vm && sender is Button {DataContext:PairInfo pair,ContextMenu:{} menu} button && (await vm.SelectAsync(pair) || pair.CanCancelRepair)) {
            menu.DataContext=vm; menu.PlacementTarget=button; menu.Placement=PlacementMode.Bottom;
            void Target(ItemCollection items) {
                foreach(var item in items.OfType<MenuItem>()) {
                    if (item.Name == nameof(vm.Sync)) item.Header=ClientText.Get(pair.CanCancelRepair ? ClientKey.Cancel : ClientKey.RepairNow);
                    item.CommandParameter=item.Tag switch { "duplicate" => pair.Definition, string duration => (pair,duration), _ => (object)pair };
                    Target(item.Items);
                }
            }
            Target(menu.Items); menu.IsOpen=true;
        }
    }
}
