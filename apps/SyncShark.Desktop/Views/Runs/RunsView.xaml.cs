using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Views.Runs;

/// <summary>The Activity list: scrolls its window through the history and keeps the reading position when rows change.</summary>
public partial class RunsView : UserControl
{
    private ScrollViewer? viewport;
    private DispatcherOperation? restorePosition;

    public RunsView()
    {
        InitializeComponent();
        Shared.DetailDismissal.Attach(this, Panel, () => ((RunsViewModel)DataContext).Detail = null);
        ((INotifyCollectionChanged)HistoryList.Items).CollectionChanged += (_, e) => KeepReadingPosition(e.Action);
        HistoryList.PreviewMouseWheel += TrackViewport;
        HistoryList.PreviewKeyDown += TrackViewport;
        HistoryList.AddHandler(ScrollBar.ScrollEvent, new ScrollEventHandler(TrackViewport), true);
        HistoryList.AddHandler(ManipulationDeltaEvent, new EventHandler<ManipulationDeltaEventArgs>(TrackViewport), true);
    }

    private void TrackViewport(object? sender, RoutedEventArgs e)
    {
        if (e is ScrollChangedEventArgs && e.OriginalSource is ScrollViewer viewer &&
            viewer.TemplatedParent == HistoryList)
        {
            viewport = viewer;
            if (restorePosition == null && DataContext is RunsViewModel model)
                VisibleRows(viewer, model);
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
        var (visible, first, last) = VisibleRows(scroll, vm);
        if (visible.Count == 0) return;
        if (delta != 0) {
            var move = delta > 0 ? ActivityRead.Older : ActivityRead.Newer;
            int demand = move == ActivityRead.Older ? first : HistoryList.Items.Count - last - 1;
            if (visible.Count == HistoryList.Items.Count)
                demand = Math.Clamp((int)Math.Ceiling(Math.Abs(delta)), 1, Math.Max(1, visible.Count - 1));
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

    // Rows on screen by display key and offset; the shown index range also goes to the view model.
    private (Dictionary<(bool, string?, string?, long), double> Visible, int First, int Last)
        VisibleRows(ScrollViewer scroll, RunsViewModel vm) =>
        VisibleRows(HistoryList, scroll, ref vm.Viewport);

    internal static (Dictionary<(bool, string?, string?, long), double> Visible,
        int First, int Last)
        VisibleRows(ListBox list, ScrollViewer scroll, ref (int First, int Count) viewport)
    {
        var visible = new Dictionary<(bool,string?,string?,long),double>();
        int first = list.Items.Count, last = -1;
        for (int i = 0; i < list.Items.Count; i++) {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not
                ListBoxItem { Content: RunLineRowViewModel row } item) continue;
            var y = item.TranslatePoint(new Point(), scroll).Y;
            if (y >= scroll.ViewportHeight || y + item.ActualHeight <= 0) continue;
            visible[row.Line.DisplayKey] = y;
            first = Math.Min(first, i);
            last = i;
        }
        if (visible.Count != 0)
            viewport = (first, last - first + 1);
        return (visible, first, last);
    }

    private void FocusDetails(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key!=System.Windows.Input.Key.F6 || !Panel.IsVisible)return;
        e.Handled=Panel.IsKeyboardFocusWithin ? HistoryList.Focus() : Panel.Focus();
    }
}
