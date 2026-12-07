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
    private FilesViewModel? attached;
    private FilesViewModel Model => attached ?? (FilesViewModel)DataContext;
    private IReadOnlyList<FilesRow>? displayed;
    private Window? window; private bool updating; private int columns,anchor;
    public FilesView()=>InitializeComponent();
    private void Attach(object sender,RoutedEventArgs e){if(DataContext is not FilesViewModel vm)return;attached=vm;window=Window.GetWindow(this);if(window!=null)window.StateChanged+=VisibilityChanged; IsVisibleChanged+=ViewVisible; Model.PropertyChanged+=Changed; UpdateRows(); Crumbs(); VisibilityChanged(null,EventArgs.Empty);}
    private void Detach(object sender,RoutedEventArgs e){if(attached==null)return;if(window!=null)window.StateChanged-=VisibilityChanged;IsVisibleChanged-=ViewVisible;Model.PropertyChanged-=Changed;Model.SetVisible(false);CancelImages();attached=null;}
    private void ViewVisible(object sender,DependencyPropertyChangedEventArgs e)=>VisibilityChanged(sender,EventArgs.Empty);
    private void VisibilityChanged(object? sender,EventArgs e){bool visible=IsVisible && window?.WindowState!=WindowState.Minimized;Model.SetVisible(visible);if(!visible)CancelImages();else QueueImages();}
    private void Changed(object? sender,PropertyChangedEventArgs e){switch(e.PropertyName){case nameof(Model.Rows):case nameof(Model.Grid):UpdateRows();break;case nameof(Model.Crumbs):CancelImages();Crumbs();break;}}
    private void BodySize(object sender,SizeChangedEventArgs e){if(DataContext is not FilesViewModel)return;System.Windows.Controls.Grid.SetColumn(Panel,Body.ActualWidth<Panel.DesiredSize.Width+Headings.DesiredSize.Width?0:1);if(Model.Grid && columns!=Columns())UpdateRows();}
    private int Columns()=>Math.Max(1,(int)((ContentPane.ActualWidth-SystemParameters.VerticalScrollBarWidth)/TileWidth));
    public const double TileWidth=128; // Tile width in DIPs; the same value drives wrapping on resize.
    private void UpdateRows(){if(DataContext is not FilesViewModel || updating)return;updating=true;try{columns=Columns();List.Visibility=Headings.Visibility=Model.Grid?Visibility.Collapsed:Visibility.Visible; Bands.Visibility=Model.Grid?Visibility.Visible:Visibility.Collapsed;
        var control=Model.Grid?Bands:List;
        var scroll=ReferenceEquals(displayed,Model.Rows) && control.Items.Count>0 ? ScrollHost(control) : null;
        var offset=scroll?.VerticalOffset;
        if(!Model.Grid && ReferenceEquals(List.ItemsSource,Model.Rows)) List.Items.Refresh();
        else List.ItemsSource=Model.Grid?null:Model.Rows;
        Bands.ItemsSource=Model.Grid?Model.Rows.Chunk(columns).ToArray():null;
        displayed=Model.Rows;
        if(!Model.Grid && Model.Selected.Count!=0)List.Restore(Model.Rows.Where(r=>r.Selected));
        Model.Selection(Model.Grid?Model.Rows.Where(r=>r.Selected).ToArray():List.SelectedItems.Cast<FilesRow>().ToArray());
        if(offset.HasValue)scroll!.ScrollToVerticalOffset(offset.Value);
    }finally{updating=false;}QueueImages();}
    private static ScrollViewer? ScrollHost(DependencyObject node){
        if(node is ScrollViewer scroll)return scroll;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(ScrollHost(VisualTreeHelper.GetChild(node,i)) is {} found)return found;
        return null;
    }
    private void ListSelection(object sender,SelectionChangedEventArgs e){if(updating || attached==null)return; foreach(FilesRow r in e.RemovedItems)r.Selected=false;foreach(FilesRow r in e.AddedItems)r.Selected=true;Model.Selection(List.SelectedItems.Cast<FilesRow>().ToArray());}
    private void CrumbSize(object sender,SizeChangedEventArgs e){if(e.WidthChanged && IsLoaded)Crumbs();}
    private void Crumbs(){Breadcrumb.Children.Clear();var crumbs=Model.Crumbs.ToArray();Button ButtonFor(FilesViewModel.Crumb c){var b=new Button{Content=c.Title,IsEnabled=!c.Current||Model.Searching,Command=Model.Go,CommandParameter=c.Location};AutomationProperties.SetName(b,c.Current?DesktopText.Format("FilesCurrent",c.Title):c.Title);b.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));return b;}
        var buttons=crumbs.Select(ButtonFor).ToArray();int roots=crumbs.TakeWhile(c=>c.Location.Path.Length==0).Count();bool fold=buttons.Length>roots+1 && buttons.Sum(b=>b.DesiredSize.Width)>Breadcrumb.ActualWidth;
        for(int i=0;i<buttons.Length;i++){if(fold && i>=roots && i<buttons.Length-1){if(i==roots){var menu=new ContextMenu();foreach(var c in crumbs.Skip(roots).SkipLast(1))menu.Items.Add(new MenuItem{Header=c.Title,Command=Model.Go,CommandParameter=c.Location});var more=new Button{Content=DesktopText.Get("FilesMore"),ContextMenu=menu,ToolTip=DesktopText.Get("FilesAncestors")};more.Click+=(_,_)=>{menu.PlacementTarget=more;menu.IsOpen=true;};Breadcrumb.Children.Add(more);}continue;}Breadcrumb.Children.Add(buttons[i]);}}
}
