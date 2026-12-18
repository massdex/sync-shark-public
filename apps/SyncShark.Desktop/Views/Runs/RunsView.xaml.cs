using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Views.Runs;

public partial class RunsView : UserControl
{
    private ScrollViewer? viewport;
    private DispatcherOperation? restorePosition;

    public RunsView()
    {
        InitializeComponent();
        ((INotifyCollectionChanged)HistoryList.Items).CollectionChanged += (_, e) => KeepReadingPosition(e.Action);
        HistoryList.PreviewMouseWheel += TrackViewport;
        HistoryList.PreviewKeyDown += TrackViewport;
        HistoryList.AddHandler(ScrollBar.ScrollEvent, new ScrollEventHandler(TrackViewport), true);
        HistoryList.AddHandler(ManipulationDeltaEvent, new EventHandler<ManipulationDeltaEventArgs>(TrackViewport), true);
    }

    private void TrackViewport(object? sender, RoutedEventArgs e)
    {
        if (e is ScrollChangedEventArgs && e.OriginalSource is ScrollViewer viewer && viewer.TemplatedParent == HistoryList)
        {
            viewport = viewer;
            if(DataContext is RunsViewModel model) MeasureRows(viewer,model,null);
        }
        // Layout, ScrollIntoView and restoration also raise ScrollChanged, but never express an outward gesture.
        if (e is ScrollChangedEventArgs || viewport is not { } scroll || restorePosition != null ||
            DataContext is not RunsViewModel { Reading: false } vm || vm.Runs.Count == 0) return;
        for (var node = e.OriginalSource as Visual; node != null && node != scroll && node != HistoryList;
             node = VisualTreeHelper.GetParent(node) as Visual)
            if (node is ScrollViewer or TextBoxBase or ComboBox or ButtonBase) return;
        double delta = e switch {
            MouseWheelEventArgs wheel => -wheel.Delta * (double)(SystemParameters.WheelScrollLines < 0
                ? vm.Runs.Count : SystemParameters.WheelScrollLines) / Mouse.MouseWheelDeltaForOneLine,
            KeyEventArgs { Key: Key.Down } => 1,
            KeyEventArgs { Key: Key.Up } => -1,
            KeyEventArgs { Key: Key.PageDown or Key.End } => vm.Runs.Count,
            KeyEventArgs { Key: Key.PageUp or Key.Home } => -vm.Runs.Count,
            ManipulationDeltaEventArgs touch when scroll.ExtentHeight > 0 =>
                -touch.DeltaManipulation.Translation.Y * vm.Runs.Count / scroll.ExtentHeight,
            ScrollEventArgs { OriginalSource: ScrollBar { Orientation: Orientation.Vertical } bar } move
                when move.ScrollEventType != ScrollEventType.EndScroll =>
                    move.NewValue == bar.Maximum ? 1 : move.NewValue == bar.Minimum ? -1 : 0,
            _ => 0
        };
        if (delta == 0 || e is not ScrollEventArgs && (delta > 0 ? scroll.VerticalOffset < scroll.ScrollableHeight : scroll.VerticalOffset > 0)) return;
        KeepReadingPosition(null, delta);
    }

    private void MeasureRows(ScrollViewer scroll, RunsViewModel vm, Dictionary<(bool,string?,string?,long),double>? visible)
    {
        int first = HistoryList.Items.Count, last = -1;
        for (int i = 0; i < HistoryList.Items.Count; i++) {
            if (HistoryList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem { Content: RunLineRowViewModel row } item) continue;
            var y = item.TranslatePoint(new Point(), scroll).Y;
            if (y >= scroll.ViewportHeight || y + item.ActualHeight <= 0) continue;
            if (visible != null) visible[row.Line.DisplayKey] = y;
            first = Math.Min(first, i);
            last = i;
        }
        vm.Viewport = last < first ? default : (first,last-first+1);
    }

    // The layout callback needs the exact row coordinates captured before this scroll, not the recycled containers.
    private async void KeepReadingPosition(NotifyCollectionChangedAction? change, double delta = 0)
    {
        if (change == NotifyCollectionChangedAction.Reset) {
            restorePosition?.Abort();
            restorePosition = null;
            return;
        }
        if (restorePosition != null || viewport is not { } scroll || DataContext is not RunsViewModel vm ||
            delta == 0 && scroll.VerticalOffset == 0) return;
        // Save display keys, not recycled containers or row bodies. Group headings contribute to the measured Y.
        var visible = new Dictionary<(bool,string?,string?,long),double>();
        MeasureRows(scroll,vm,visible);
        var (first,count) = vm.Viewport;
        int last = first + count - 1;
        if (visible.Count == 0) return;
        if (delta != 0) {
            var move = delta > 0 ? ActivityRead.Older : ActivityRead.Newer;
            int demand = move == ActivityRead.Older ? first : HistoryList.Items.Count - last - 1;
            if (visible.Count == HistoryList.Items.Count) {
                int overlap = visible.Count > 1 ? visible.Count - 1 : 1;
                demand = Math.Min((int)Math.Ceiling(Math.Abs(delta)), overlap);
            }
            if (!await vm.Scroll(move, demand) || DataContext != vm) return;
            restorePosition?.Abort();
        }
        restorePosition = Dispatcher.InvokeAsync(() => {
            restorePosition = null;
            if (viewport != scroll || DataContext != vm) return;
            var anchor = vm.Runs.FirstOrDefault(row => visible.ContainsKey(row.Line.DisplayKey));
            if (anchor == null) {
                if (delta > 0) scroll.ScrollToTop();
                if (delta < 0) scroll.ScrollToBottom();
                return;
            }
            var generator = HistoryList.ItemContainerGenerator;
            if (generator.ContainerFromItem(anchor) == null) {
                HistoryList.ScrollIntoView(anchor);
                HistoryList.UpdateLayout();
            }
            if (generator.ContainerFromItem(anchor) is ListBoxItem current)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + current.TranslatePoint(new Point(), scroll).Y - visible[anchor.Line.DisplayKey]);
        }, DispatcherPriority.ContextIdle);
    }

    private void FocusDetails(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key!=System.Windows.Input.Key.F6 || !Panel.IsVisible)return;
        e.Handled=Panel.IsKeyboardFocusWithin ? HistoryList.Focus() : Panel.Focus();
    }
}
