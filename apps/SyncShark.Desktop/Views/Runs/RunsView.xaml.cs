using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Views.Runs;

public partial class RunsView : UserControl
{
    private ScrollViewer? viewport;
    private double? requestedOffset;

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
        if (e.Action == NotifyCollectionChangedAction.Reset) { requestedOffset = null; return; }
        if (viewport is not {} scroll || scroll.VerticalOffset == 0) return;
        // Keep the row being read in place as newer rows arrive above it; at the top, follow the feed.
        var offset = requestedOffset ?? scroll.VerticalOffset;
        var delta = e.Action switch {
            NotifyCollectionChangedAction.Add when e.NewStartingIndex < offset => e.NewItems!.Count,
            NotifyCollectionChangedAction.Remove when e.OldStartingIndex < offset => -e.OldItems!.Count,
            _ => 0
        };
        if (delta == 0) return;
        if (requestedOffset == null) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => {
            if (requestedOffset is {} target && viewport == scroll) scroll.ScrollToVerticalOffset(target);
            requestedOffset = null;
        });
        requestedOffset = offset + delta;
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
