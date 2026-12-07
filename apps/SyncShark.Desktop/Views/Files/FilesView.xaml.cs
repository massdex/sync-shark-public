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
    private bool updating; private int columns,anchor;
    public FilesView()=>InitializeComponent();
    private void Attach(object sender,RoutedEventArgs e){if(DataContext is not FilesViewModel vm)return;attached=vm;Model.PropertyChanged+=Changed;UpdateRows();Crumbs();}
    private void Detach(object sender,RoutedEventArgs e){if(attached==null)return;attached.PropertyChanged-=Changed;CancelImages();attached=null;}
    private void Changed(object? sender,PropertyChangedEventArgs e){switch(e.PropertyName){case nameof(Model.Rows):case nameof(Model.Grid):UpdateRows();break;case nameof(Model.Crumbs):CancelImages();Crumbs();break;case nameof(Model.Visible):if(Model.Visible)QueueImages();else CancelImages();break;}}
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
    private void Crumbs()
    {
        Breadcrumb.Children.Clear();
        var crumbs=Model.Crumbs.ToArray();
        var style=(Style)FindResource("PathSegment");
        Button Segment(FilesViewModel.Crumb crumb){
            var button=new Button {Content=crumb.Title,Style=style,Command=Model.Go,CommandParameter=crumb.Location};
            if(crumb.Current)button.FontWeight=FontWeights.SemiBold;
            AutomationProperties.SetName(button,crumb.Current?DesktopText.Format("FilesCurrent",crumb.Title):crumb.Title);
            button.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));return button;
        }
        var buttons=crumbs.Select(Segment).ToArray();
        const double chevronWidth=12;
        Presentation.CommandGlyph Chevron()=>new(){IconName="right",Width=chevronWidth,Height=chevronWidth,VerticalAlignment=VerticalAlignment.Center};
        bool fold=buttons.Length>2 && buttons.Sum(b=>b.DesiredSize.Width)+(buttons.Length-1)*chevronWidth>Breadcrumb.ActualWidth;
        for(int i=0;i<buttons.Length;i++){
            if(i>0)Breadcrumb.Children.Add(Chevron());
            if(fold && i==1){
                var menu=new ContextMenu{Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,Style=(Style)FindResource("WorkspaceMenu")};
                foreach(var c in crumbs.Skip(1).SkipLast(1))menu.Items.Add(new MenuItem{Header=c.Title,Icon=new Presentation.CommandGlyph{IconName="folder"},Command=Model.Go,CommandParameter=c.Location});
                var more=new Presentation.OverflowMenuButton{Style=style,Content=DesktopText.Get("FilesMore"),ContextMenu=menu,ToolTip=DesktopText.Get("FilesAncestors")};
                AutomationProperties.SetName(more,(string)more.ToolTip);
                Breadcrumb.Children.Add(more);i=buttons.Length-2;
            }else Breadcrumb.Children.Add(buttons[i]);
        }
    }
}
