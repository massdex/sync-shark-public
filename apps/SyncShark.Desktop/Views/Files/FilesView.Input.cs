using System.Windows.Controls.Primitives;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Views.Files;

public partial class FilesView : UserControl
{
    private static FilesRow? Row(object? target) => (target as FrameworkElement)?.DataContext as FilesRow;

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (Row(e.OriginalSource) is { } row) Model.Open(row);
    }

    private void SelectContext(object sender, MouseButtonEventArgs e)
    {
        if (Row(e.OriginalSource) is { } row && !row.Selected) List.SelectedItem = row;
    }

    private void TileContext(object sender, MouseButtonEventArgs e)
    {
        if (Row(sender) is { } row && !row.Selected) TileSelect(row, ModifierKeys.None);
    }

    private void More(object sender, RoutedEventArgs e)
    {
        if (Row(sender) is not { } row) return;
        if (!row.Selected) List.SelectedItem = row;
        ((Presentation.OverflowMenuButton)sender).ContextMenu = RowActions();
    }

    private ContextMenu? RowActions()
    {
        var actions = Model.RowActions;
        if (actions.Count == 0) return null;
        var menu = Presentation.WorkspaceMenuItem.Menu();
        foreach (var a in actions) menu.Items.Add(Presentation.WorkspaceMenuItem.Entry(a.Label, a.Icon, a.Command));
        return menu;
    }

    private void RowMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (RowActions() is not { } menu) return; // A context menu opens at the mouse by itself.
        menu.PlacementTarget = (FrameworkElement)sender;
        menu.IsOpen = true;
    }

    private void MouseNavigation(object sender, MouseButtonEventArgs e)
    {
        var command = e.ChangedButton == MouseButton.XButton1 ? Model.Back : e.ChangedButton == MouseButton.XButton2 ? Model.Forward : null;
        if (command == null) return;
        command.Execute(null);
        e.Handled = true;
    }

    // One table: one case for each key, so its length is the number of keys.
    private void Keys(object sender, KeyEventArgs e)
    {
        if (FolderEditor.IsOpen || e.OriginalSource is TextBox) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key, Keyboard.Modifiers)
        {
            case (Key.F, ModifierKeys.Control) when !Model.All:
                Header.ShowSearch();
                break;
            case (Key.Left, ModifierKeys.Alt):
                Model.Back.Execute(null);
                break;
            case (Key.Right, ModifierKeys.Alt):
                Model.Forward.Execute(null);
                break;
            case (Key.Up, ModifierKeys.Alt):
            case (Key.Back, ModifierKeys.None):
                Model.Up();
                break;
            case (Key.F2, ModifierKeys.None):
                Model.RenameFile.Execute(null);
                break;
            case (Key.Delete, ModifierKeys.None):
                Model.DeleteFiles.Execute(null);
                break;
            case (Key.F10, ModifierKeys.Shift):
            case (Key.Apps, ModifierKeys.None):
                if (RowActions() is { } menu)
                {
                    menu.Placement = PlacementMode.Bottom;
                    menu.PlacementTarget = Keyboard.FocusedElement as FrameworkElement ?? List;
                    menu.IsOpen = true;
                }
                break;
            case (Key.F5, _):
                Model.Reload();
                break;
            case (Key.Escape, _):
                if (Model.CancelPending.CanExecute(null)) Model.CancelPending.Execute(null);
                else if (Model.Searching) Model.Search = "";
                else ClearSelection();
                break;
            case (Key.Enter, _) when Model.Selected.Count == 1 && (List.IsKeyboardFocusWithin || Bands.IsKeyboardFocusWithin):
                Model.Open(Model.Selected[0]);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OpenFolderEditor(object sender, RoutedEventArgs e)
    {
        FolderEditor.PlacementTarget = (Button)sender;
        FolderEditor.IsOpen = true;
        ChildNameBox.Focus();
    }

    private void CloseFolderEditor(object sender, RoutedEventArgs e)
    {
        FolderEditor.IsOpen = false;
        var sign = FolderEditor.PlacementTarget;
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(sign), sign);
        sign.Focus();
    }

    private void FolderKeys(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        CloseFolderEditor(sender, e);
        if (e.Key == Key.Enter) Model.NewFolder.Execute(null);
    }

    private Location? DropTarget(object target)
    {
        if (!Model.CanCreate) return null;
        var row = Row(target);
        return row == null ? Model.Current : row.Item.IsFolder && row.Item.Deleted != true ? Model.Current with { Path = row.Path } : null;
    }

    private void DragFiles(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && DropTarget(e.OriginalSource) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DropTarget(e.OriginalSource) is { } place && e.Data.GetData(DataFormats.FileDrop) is string[] paths) await Model.UploadPaths(paths, place);
    }

    private void ClearSelection()
    {
        if (!Model.Grid)
        {
            List.UnselectAll();
            return;
        }
        foreach (var r in Model.Selected) r.Selected = false;
        Model.Selection([]);
    }

    private void TileClick(object sender, MouseButtonEventArgs e)
    {
        if (Row(sender) is not { } row) return;
        ((UIElement)sender).Focus();
        TileSelect(row, Keyboard.Modifiers);
        if (e.ClickCount == 2) Model.Open(row);
        e.Handled = true;
    }

    // The anchor is the clicked row's item, found again in the current order: a sort, folder change or live refresh moves rows, and a gone row starts a new anchor.
    private void TileSelect(FilesRow row, ModifierKeys mods)
    {
        var all = (List<FilesRow>)Model.Rows;
        int index = all.IndexOf(row);
        int from = mods.HasFlag(ModifierKeys.Shift) && anchor != null ? all.FindIndex(r => FilesRow.Identity.Equals(r, anchor)) : -1;
        if (!mods.HasFlag(ModifierKeys.Control)) ClearSelection();
        if (from >= 0)
        {
            for (int i = Math.Min(index, from); i <= Math.Max(index, from); i++) all[i].Selected = true;
        }
        else
        {
            row.Selected = !row.Selected;
            anchor = row;
        }
        Model.Selection(all.Where(r => r.Selected).ToArray());
    }

    private void TileKey(object sender, KeyEventArgs e)
    {
        if (Row(sender) is { } row) e.Handled = SelectByKey(row, e.Key, Keyboard.Modifiers);
    }

    private bool SelectByKey(FilesRow row, Key key, ModifierKeys mods)
    {
        var all = (List<FilesRow>)Model.Rows;
        int index = all.IndexOf(row);
        if (key == Key.A && mods == ModifierKeys.Control)
        {
            foreach (var item in all) item.Selected = true;
            Model.Selection(all.ToArray());
            return true;
        }
        if (key == Key.Space)
        {
            TileSelect(row, mods);
            return true;
        }
        var next = key switch
        {
            Key.Left => index - 1,
            Key.Right => index + 1,
            Key.Up => index - columns,
            Key.Down => index + columns,
            Key.Home => 0,
            Key.End => all.Count - 1,
            _ => -1,
        };
        if (next < 0 || next >= all.Count) return false;
        var band = Bands.Items[next / columns];
        Bands.ScrollIntoView(band);
        Bands.UpdateLayout();
        if (Bands.ItemContainerGenerator.ContainerFromItem(band) is DependencyObject container) FindTile(container, all[next])?.Focus();
        TileSelect(all[next], mods);
        return true;
    }

    private static ListBoxItem? FindTile(DependencyObject node, FilesRow row)
    {
        if (node is ListBoxItem tile && tile.DataContext == row) return tile;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindTile(VisualTreeHelper.GetChild(node, i), row) is { } found) return found;
        return null;
    }
}
