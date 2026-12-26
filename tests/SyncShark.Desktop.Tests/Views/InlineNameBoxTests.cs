using System.Windows.Input;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Views.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>When a typed row name is saved.</summary>
[Collection(nameof(WpfCollection))]
public sealed class InlineNameBoxTests(WpfTestApp wpf)
{
    /// <summary>The box's own menu and a switch to another program leave the half-typed name open.</summary>
    [Fact]
    public void Only_focus_that_moves_to_another_control_saves_the_name() => wpf.Run(_ =>
    {
        var saves = 0;
        var box = new InlineNameBox { Text = "Rep", Commit = new AsyncRelayCommand(_ => { saves++; return Task.CompletedTask; }, null, error => Assert.Fail(error.Message)) };
        var other = new Button { Content = "Other" };
        var window = new Window { Content = new StackPanel { Children = { box, other } }, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            var menu = box.ContextMenu;
            Leave(menu);
            Leave((MenuItem)menu.Items[2]);
            Leave(null);
            Assert.Equal(0, saves);
            Leave(other);
            Assert.Equal(1, saves);
        }
        finally { window.Close(); }

        void Leave(IInputElement? next) => box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, box, next)
            { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
    });
}
