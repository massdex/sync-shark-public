using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Views.Runs;

/// <summary>The run lines view; it pauses auto-scroll while the user reads scrollback (design section 6).</summary>
public partial class RunDetailView : UserControl
{
    private RunDetailViewModel? _viewModel;
    private ScrollViewer? _scrollViewer;
    private bool _linesSubscribed;
    private bool _autoScroll = true;

    /// <summary>Creates the view.</summary>
    public RunDetailView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _scrollViewer = FindScrollViewer(LinesList);
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged += OnScrollChanged;
        }

        SubscribeLines();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer = null;
        }

        UnsubscribeLines();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnsubscribeLines();
        _viewModel = e.NewValue as RunDetailViewModel;
        _autoScroll = true;
        if (IsLoaded)
        {
            SubscribeLines();
        }
    }

    private void SubscribeLines()
    {
        if (!_linesSubscribed && _viewModel is not null)
        {
            _viewModel.Lines.CollectionChanged += OnLinesChanged;
            _linesSubscribed = true;
            _viewModel.SetFollowing(_autoScroll);
        }
    }

    private void UnsubscribeLines()
    {
        if (_linesSubscribed && _viewModel is not null)
        {
            _viewModel.Lines.CollectionChanged -= OnLinesChanged;
            _linesSubscribed = false;
            _viewModel.SetFollowing(false);
        }
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_autoScroll && _viewModel is { Lines.Count: > 0 })
        {
            LinesList.ScrollIntoView(_viewModel.Lines[^1]);
        }
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_scrollViewer is null)
        {
            return;
        }

        var follow = _scrollViewer.VerticalOffset >= _scrollViewer.ScrollableHeight - 1;
        if (_autoScroll != follow) { _autoScroll=follow; _viewModel?.SetFollowing(follow); }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer viewer)
        {
            return viewer;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            var found = FindScrollViewer(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
