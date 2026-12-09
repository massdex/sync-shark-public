using System.Windows.Controls.Primitives;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Views.Files;

public partial class FilesView : UserControl
{
    private static FilesRow? Row(object? target)=> (target as FrameworkElement)?.DataContext as FilesRow;
    private void OpenRow(object sender,MouseButtonEventArgs e){if(Row(e.OriginalSource) is {} row)Model.Open(row);}
    private void SelectContext(object sender,MouseButtonEventArgs e){if(Row(e.OriginalSource) is {} row && !row.Selected)List.SelectedItem=row;}
    private void TileContext(object sender,MouseButtonEventArgs e){if(Row(sender) is {} row && !row.Selected)TileSelect(row,ModifierKeys.None);}
    private void More(object sender,RoutedEventArgs e){
        if(Row(sender) is not {} row)return;
        if(!row.Selected)List.SelectedItem=row;
        ((Presentation.OverflowMenuButton)sender).ContextMenu=RowActions(PlacementMode.Bottom);
    }
    private ContextMenu? RowActions(PlacementMode placement){
        if(!Model.OpenOnline.CanExecute(null))return null;
        var menu=List.ContextMenu;menu.DataContext=Model;menu.Placement=placement;return menu;
    }
    private void RowMenu(object sender,ContextMenuEventArgs e){
        e.Handled=true;if(RowActions(PlacementMode.MousePoint) is not {} menu)return;
        menu.PlacementTarget=(FrameworkElement)sender;menu.IsOpen=true;
    }
    private void MouseNavigation(object sender,MouseButtonEventArgs e){var command=e.ChangedButton==MouseButton.XButton1?Model.Back:e.ChangedButton==MouseButton.XButton2?Model.Forward:null;if(command!=null){command.Execute(null);e.Handled=true;}}
    private void Keys(object sender,KeyEventArgs e){if(e.OriginalSource is TextBox)return;var key=e.Key==Key.System?e.SystemKey:e.Key;switch(key,Keyboard.Modifiers){case(Key.F,ModifierKeys.Control) when !Model.All:Header.ShowSearch();break;case(Key.Left,ModifierKeys.Alt):Model.Back.Execute(null);break;case(Key.Right,ModifierKeys.Alt):Model.Forward.Execute(null);break;case(Key.Up,ModifierKeys.Alt):case(Key.Back,ModifierKeys.None):Model.Up();break;case(Key.F5,_):Model.Reload();break;case(Key.Escape,_):if(Model.Searching)Model.Search="";else ClearSelection();break;case(Key.Enter,_) when Model.Selected.Count==1 && (List.IsKeyboardFocusWithin||Bands.IsKeyboardFocusWithin):Model.Open(Model.Selected[0]);break;default:return;}e.Handled=true;}
    private void ClearSelection(){if(Model.Grid){foreach(var r in Model.Selected)r.Selected=false;Model.Selection([]);}else List.UnselectAll();}
    private void TileClick(object sender,MouseButtonEventArgs e){if(Row(sender) is not {} r)return;((UIElement)sender).Focus();TileSelect(r,Keyboard.Modifiers);if(e.ClickCount==2)Model.Open(r);e.Handled=true;}
    // The anchor is the clicked row's key, found again in the current order: a sort, folder change or live refresh moves rows, and a gone row starts a new anchor.
    internal void TileSelect(FilesRow row,ModifierKeys mods){var all=(List<FilesRow>)Model.Rows;int index=all.IndexOf(row),from=all.FindIndex(r=>RowKey(r)==anchor);if(!mods.HasFlag(ModifierKeys.Control))ClearSelection();if(mods.HasFlag(ModifierKeys.Shift) && from>=0){for(int i=Math.Min(index,from);i<=Math.Max(index,from);i++)all[i].Selected=true;}else{row.Selected=!row.Selected;anchor=RowKey(row);}Model.Selection(all.Where(r=>r.Selected).ToArray());}
    private static string RowKey(FilesRow row)=>row.Account??row.Path;
    private void TileKey(object sender,KeyEventArgs e){if(Row(sender) is {} row)e.Handled=SelectByKey(row,e.Key,Keyboard.Modifiers);}
    internal bool SelectByKey(FilesRow r,Key key,ModifierKeys mods){var all=(List<FilesRow>)Model.Rows;int index=all.IndexOf(r);
        if(key==Key.A && mods==ModifierKeys.Control){foreach(var item in all)item.Selected=true;Model.Selection(all.ToArray());}
        else if(key==Key.Space)TileSelect(r,mods);else {var next=key switch{Key.Left=>index-1,Key.Right=>index+1,Key.Up=>index-columns,Key.Down=>index+columns,Key.Home=>0,Key.End=>all.Count-1,_=>-1};if(next<0 || next>=all.Count)return false;var band=Bands.Items[next/columns];Bands.ScrollIntoView(band);Bands.UpdateLayout();if(Bands.ItemContainerGenerator.ContainerFromItem(band) is DependencyObject container) FindTile(container,all[next])?.Focus();TileSelect(all[next],mods);}return true;}
    private static ListBoxItem? FindTile(DependencyObject node,FilesRow r){if(node is ListBoxItem tile && tile.DataContext==r)return tile;for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(FindTile(VisualTreeHelper.GetChild(node,i),r) is {} found)return found;return null;}
}
