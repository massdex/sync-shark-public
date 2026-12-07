using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Views.Runs;

public partial class RunsView : UserControl
{
    private ScrollViewer? viewport;
    private DispatcherOperation? restorePosition;

    public RunsView()
    {
        InitializeComponent();
        ((INotifyCollectionChanged)HistoryList.Items).CollectionChanged += KeepReadingPosition;
    }

    private void TrackViewport(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer && viewer.TemplatedParent == HistoryList) viewport = viewer;
    }

    private void KeepReadingPosition(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset) { restorePosition?.Abort(); restorePosition = null; return; }
        if (restorePosition != null || viewport is not {} scroll || scroll.VerticalOffset == 0 || VisibleRow(scroll) is not {} row) return;
        // Group headers change the extent independently of row count. Preserve the actual reading row's Y.
        var anchor = row.Content;
        var y = row.TranslatePoint(new Point(), scroll).Y;
        restorePosition = Dispatcher.InvokeAsync(() => {
            restorePosition = null;
            if (viewport != scroll) return;
            var current = Container();
            if (current == null && HistoryList.Items.Contains(anchor)) {
                HistoryList.ScrollIntoView(anchor); HistoryList.UpdateLayout();
                current = Container();
            }
            if (current != null) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + current.TranslatePoint(new Point(), scroll).Y - y);
        }, DispatcherPriority.ContextIdle);

        ListBoxItem? Container() => HistoryList.ItemContainerGenerator.ContainerFromItem(anchor) as ListBoxItem;

        ListBoxItem? VisibleRow(DependencyObject node) {
            if (node is ListBoxItem item) {
                var y = item.TranslatePoint(new Point(), scroll).Y;
                return y < scroll.ActualHeight && y + item.ActualHeight > 0 ? item : null;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (VisibleRow(VisualTreeHelper.GetChild(node, i)) is {} found) return found;
            return null;
        }
    }

    private void FocusDetails(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key!=System.Windows.Input.Key.F6 || !Panel.IsVisible)return;
        e.Handled=Panel.IsKeyboardFocusWithin ? HistoryList.Focus() : Panel.Focus();
    }

    private void ConnectShell(object sender,RoutedEventArgs args)
    {
        if(Window.GetWindow(this)?.DataContext is not ShellViewModel shell || DataContext is not RunsViewModel history)return;
        history.OpenPair=id=>{shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.PairsPage);shell.PairsPage.SelectPair(id);};
    }
}
