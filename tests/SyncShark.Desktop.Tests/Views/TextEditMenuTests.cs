using System.Windows.Input;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class TextEditMenuTests(WpfTestApp wpf)
{
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Text_field_opens_house_menu_with_edit_commands_for_that_field(string theme) => wpf.Run(theme, app =>
    {
        var field = new TextBox { Text = "Search folders", Width = 260 };
        var window = new Window { Content = field, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            Assert.Same(app.FindResource(typeof(TextBox)), field.Style);
            var menu = Assert.IsType<ContextMenu>(field.ContextMenu);
            field.Select(0, 6);
            menu.PlacementTarget = field;
            menu.IsOpen = true;
            try
            {
                menu.UpdateLayout();
                Assert.Same(app.FindResource("WorkspaceMenu"), menu.Style);
                var items = menu.Items.Cast<object>().Select(Assert.IsType<WorkspaceMenuItem>).ToArray();
                Assert.Equal(new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste, ApplicationCommands.SelectAll }, items.Select(i => i.Command));
                Assert.All(items, item => {
                    Assert.Same(field, item.CommandTarget);
                    Assert.IsType<CommandGlyph>(item.Icon);
                });
                CommandManager.InvalidateRequerySuggested();
                field.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.True(items[0].IsEnabled && items[1].IsEnabled && items[^1].IsEnabled);
                ((RoutedCommand)items[^1].Command).Execute(null, items[^1].CommandTarget);
                Assert.Equal(field.Text, field.SelectedText);
            }
            finally { menu.IsOpen = false; }
        }
        finally { window.Close(); }
    });
}
