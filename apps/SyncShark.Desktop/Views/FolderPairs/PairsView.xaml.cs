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

    private PairsViewModel? Target(object sender)
    {
        if (DataContext is not PairsViewModel vm || sender is not FrameworkElement { DataContext: ReleasedPair pair }) return null;
        vm.Selected = pair;
        return ReferenceEquals(vm.Selected, pair) ? vm : null;
    }

    private void SetLive(object sender, RoutedEventArgs e)
    {
        var vm = Target(sender);
        if (vm != null) vm.Live.Execute(null);
        // Re-read the host value even after a refused edit or cancelled draft switch.
        ((CheckBox)sender).GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
    }

    private void OpenActions(object sender, RoutedEventArgs e)
    {
        if (Target(sender) is {} vm && sender is Button { ContextMenu: {} menu } button)
        { menu.DataContext = vm; menu.PlacementTarget = button; menu.IsOpen = true; }
    }
}
