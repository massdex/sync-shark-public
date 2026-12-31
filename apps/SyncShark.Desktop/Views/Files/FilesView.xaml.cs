using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.Views.Files;

/// <summary>Shows the Files page as a list or a grid with its path bar, detail panel and previews.</summary>
public partial class FilesView : UserControl
{
    private FilesViewModel? attached;
    private FilesViewModel Model => attached ?? (FilesViewModel)DataContext;
    private IReadOnlyList<FilesRow>? displayed;
    private bool updating;
    private int columns;
    private FilesRow? anchor;

    public FilesView()
    {
        InitializeComponent();
        Shared.DetailDismissal.Attach(this, Panel, ClearSelection);
        ThumbnailFailure.Tag = new Presentation.AsyncRelayCommand(_ => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Retry.ToString()); return LoadImages(); }, null, error => ThumbnailFailure.Content = Model.Report(error));
    }

    private void Attach(object sender, RoutedEventArgs e)
    {
        if (DataContext is not FilesViewModel vm) return;
        attached = vm;
        Model.PropertyChanged += Changed;
        Model.Media.PropertyChanged += Changed;
        UpdateRows();
    }

    private void Detach(object sender, RoutedEventArgs e)
    {
        if (attached == null) return;
        attached.PropertyChanged -= Changed;
        attached.Media.PropertyChanged -= Changed;
        ClearPreview();
        LeaveFolder();
        attached = null;
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Model.Media.Pdf):
            case nameof(Model.Media.Video):
                RenderMedia();
                break;
            case nameof(Model.Rows):
            case nameof(Model.Grid):
                UpdateRows();
                break;
            case nameof(Model.Visible) when Model.Visible:
                QueueImages();
                break;
            case nameof(Model.Visible):
            case nameof(Model.Crumbs):
                LeaveFolder();
                break;
            case nameof(Model.ShowDeleted):
                CancelImages();
                break;
        }
    }

    private void LeaveFolder()
    {
        FolderEditor.IsOpen = false;
        CancelImages();
    }

    private void BodySize(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is not FilesViewModel) return;
        System.Windows.Controls.Grid.SetColumn(Panel, Body.ActualWidth < Panel.DesiredSize.Width + Headings.DesiredSize.Width ? 0 : 1);
        if (Model.Grid && columns != Columns()) UpdateRows();
    }

    private int Columns()
    {
        var tileWidth = (double)FindResource("TileWidth");
        var columnsThatFit = (int)((ContentPane.ActualWidth - SystemParameters.VerticalScrollBarWidth) / tileWidth);
        return columnsThatFit > 0 ? columnsThatFit : 1;
    }

    private void UpdateRows()
    {
        if (DataContext is not FilesViewModel || updating) return;
        updating = true;
        try
        {
            columns = Columns();
            List.Visibility = Headings.Visibility = Model.Grid ? Visibility.Collapsed : Visibility.Visible;
            Bands.Visibility = Model.Grid ? Visibility.Visible : Visibility.Collapsed;
            var control = Model.Grid ? Bands : List;
            var scroll = ReferenceEquals(displayed, Model.Rows) && control.Items.Count > 0 ? ScrollHost(control) : null;
            var offset = scroll?.VerticalOffset;
            if (!Model.Grid && ReferenceEquals(List.ItemsSource, Model.Rows)) List.Items.Refresh();
            else List.ItemsSource = Model.Grid ? null : Model.Rows;
            Bands.ItemsSource = Model.Grid ? Model.Rows.Chunk(columns).ToArray() : null;
            displayed = Model.Rows;
            if (!Model.Grid && Model.Selected.Count != 0) List.Restore(Model.Rows.Where(r => r.Selected));
            Model.Selection(Model.Grid ? Model.Rows.Where(r => r.Selected).ToArray() : List.SelectedItems.Cast<FilesRow>().ToArray());
            if (offset.HasValue) scroll!.ScrollToVerticalOffset(offset.Value);
        }
        finally { updating = false; }
        QueueImages();
    }

    private static ScrollViewer? ScrollHost(DependencyObject node)
    {
        if (node is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (ScrollHost(VisualTreeHelper.GetChild(node, i)) is {} found) return found;
        return null;
    }

    private void ListSelection(object sender, SelectionChangedEventArgs e)
    {
        if (updating || attached == null) return;
        foreach (FilesRow r in e.RemovedItems) r.Selected = false;
        foreach (FilesRow r in e.AddedItems) r.Selected = true;
        Model.Selection(List.SelectedItems.Cast<FilesRow>().ToArray());
    }

    private void CrumbSize(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitPath();
    }

    private void PathRealized(object sender, RoutedEventArgs e) => FitPath();

    // One function: measuring shows every crumb first, and the same measured rows then decide which of them hide and what the overflow menu lists instead.
    private void FitPath()
    {
        if (Breadcrumb == null || Breadcrumb.Items.Count == 0) return;
        var rows = new List<StackPanel>();
        for (int i = 0; i < Breadcrumb.Items.Count; i++)
        {
            if (Breadcrumb.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter c || VisualTreeHelper.GetChildrenCount(c) == 0 || VisualTreeHelper.GetChild(c, 0) is not StackPanel panel) return;
            rows.Add(panel);
        }
        var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
        double width = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var arrow = (FrameworkElement)row.Children[0];
            var button = (Button)row.Children[1];
            arrow.Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible;
            button.Visibility = Visibility.Visible;
            row.Visibility = Visibility.Visible;
            arrow.Measure(unbounded);
            button.Measure(unbounded);
            width += arrow.DesiredSize.Width + button.DesiredSize.Width;
        }
        if (rows.Count < 3) return;
        var host = (ContentControl)rows[1].Children[2];
        bool fold = width > Breadcrumb.ActualWidth;
        host.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
        if (!fold) return;
        rows[1].Children[1].Visibility = Visibility.Collapsed;
        if (host.ContentTemplate == null)
        {
            host.ContentTemplate = (DataTemplate)host.Tag;
            host.Content = Model;
        }
        host.ApplyTemplate();
        host.Measure(unbounded);
        if (VisualTreeHelper.GetChildrenCount(host) > 0 && VisualTreeHelper.GetChild(host, 0) is ContentPresenter presenter)
        {
            presenter.ApplyTemplate();
            var overflow = (Presentation.OverflowMenuButton)VisualTreeHelper.GetChild(presenter, 0);
            var menu = Presentation.WorkspaceMenuItem.Menu();
            foreach (var crumb in Breadcrumb.Items.Cast<Crumb>().Skip(1).SkipLast(1)) menu.Items.Add(Presentation.WorkspaceMenuItem.Entry(crumb.Title, "folder", Model.Go, crumb.Location));
            overflow.ContextMenu = menu;
        }
        foreach (var row in rows.Skip(2).SkipLast(1)) row.Visibility = Visibility.Collapsed;
    }
}
