using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Massdex.SyncShark.Desktop.Views.Shared;

/// <summary>Closes a page's details panel on Escape and on a click outside it.</summary>
internal static class DetailDismissal
{
    internal static void Attach(UserControl page, FrameworkElement panel, Action clear)
    {
        panel.Loaded += (_, _) => {
            if (Window.GetWindow(panel) is not { } window) return;
            window.KeyDown += KeyDown;
            window.PreviewMouseDown += MouseDown;
            panel.Unloaded += Detach;

            void Detach(object sender, RoutedEventArgs e)
            {
                window.KeyDown -= KeyDown;
                window.PreviewMouseDown -= MouseDown;
                panel.Unloaded -= Detach;
            }
        };

        bool Open() => panel.IsVisible && panel.ActualWidth > 0;

        // Runs after the focused control, so an open list, a filter popup or the page uses Escape first.
        void KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || !Open()) return;
            clear();
            e.Handled = true;
        }

        void MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!Open()) return;
            // Rows handle their own selection, including range and context clicks; scrolling the page changes none.
            for (var node = e.OriginalSource as DependencyObject; node != null;
                 node = node is FrameworkContentElement content ? content.Parent : VisualTreeHelper.GetParent(node))
                if (node == panel || node is ListBoxItem or ScrollBar && page.IsAncestorOf(node)) return;
            clear();
        }
    }
}
