using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Massdex.SyncShark.Desktop.Views.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>What closes the details panel of a page.</summary>
[Collection(nameof(WpfCollection))]
public sealed class DetailDismissalTests(WpfTestApp wpf)
{
    /// <summary>Scrolling keeps the selection, and a control that uses Escape itself gets it first.</summary>
    [Fact]
    public void Scrolling_and_an_Escape_used_by_a_control_leave_the_details_open() => wpf.Run(_ =>
    {
        var closed = 0;
        var list = new ListBox { Height = 100, ItemsSource = Enumerable.Range(0, 100) };
        var choices = new ComboBox { Items = { "First", "Second" } };
        var panel = new ContentControl { Content = "Details" };
        var page = new UserControl { Content = new StackPanel { Children = { list, choices, panel } } };
        DetailDismissal.Attach(page, panel, () => closed++);
        var window = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            Press(XamlSmokeTests.FindVisualChildren<Thumb>(list).First(thumb => thumb.IsVisible));
            choices.IsDropDownOpen = true;
            Escape(choices);
            Assert.False(choices.IsDropDownOpen);
            Assert.Equal(0, closed);
            Escape(choices);
            Assert.Equal(1, closed);
            Press(page);
            Assert.Equal(2, closed);
        }
        finally { window.Close(); }

        static void Press(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });
        // As the keyboard does: the preview first, then the key itself.
        static void Escape(UIElement target)
        {
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(key);
            if (key.Handled) return;
            key.RoutedEvent = Keyboard.KeyDownEvent;
            target.RaiseEvent(key);
        }
    });
}
