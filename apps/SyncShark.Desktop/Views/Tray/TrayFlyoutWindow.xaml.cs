using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Views.Tray;

/// <summary>The tray activity and notices flyout.</summary>
public partial class TrayFlyoutWindow : Window
{
    /// <summary>Creates the flyout.</summary>
    public TrayFlyoutWindow()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => (DataContext as ViewModels.Tray.TrayViewModel)?.SetFeedOpen(IsVisible);
        KeyDown += OnKeyDown;
    }

    /// <summary>Places the flyout at the bottom-right of the cursor's monitor and shows it.</summary>
    public void ShowNearCursor()
    {
        ShowNearCursor(TrayPlacement.Place);
    }

    /// <summary>Test seam and production path: a refused native placement never shows the flyout.</summary>
    internal void ShowNearCursor(Func<Window, bool> place)
    {
        if (!place(this))
        {
            return;
        }

        Show();
        Activate();
        Focus();
        if (!place(this))
        {
            Hide();
        }
    }

    private void TrackViewport(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer scroll && scroll.TemplatedParent == sender &&
            DataContext is ViewModels.Tray.TrayViewModel tray)
        {
            Runs.RunsView.VisibleRows((ListBox)sender, scroll, ref tray.Viewport);
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
        }
    }
}
