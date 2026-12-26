using System.IO;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using System.Xml.Linq;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.Layout;
using Massdex.SyncShark.Desktop.Tests.Views;

namespace Massdex.SyncShark.Desktop.Tests.Presentation;

/// <summary>When and where the menu behind a More button appears.</summary>
[Collection(nameof(WpfCollection))]
public sealed class OverflowMenuButtonTests(WpfTestApp wpf)
{
    /// <summary>A menu opened from the keyboard belongs to its button, not to the mouse pointer.</summary>
    [Fact]
    public void The_menu_opens_under_its_button() => wpf.Run(_ =>
    {
        var button = new OverflowMenuButton { ContextMenu = WorkspaceMenuItem.Menu() };
        var window = new Window { Content = button, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var before = OffscreenWindows.Shown.Count;
            window.Show();
            Assert.True(OffscreenWindows.Shown.Count > before); // Without this the run's check for windows on a monitor would look at nothing.
            Invoke(button);
            Assert.True(button.ContextMenu.IsOpen);
            Assert.Same(button, button.ContextMenu.PlacementTarget);
            Assert.Equal(PlacementMode.Bottom, button.ContextMenu.Placement);
        }
        finally { button.ContextMenu.IsOpen = false; window.Close(); }
    });

    /// <summary>The Activity row names its menu, so a shown row builds none, and the button still opens it.</summary>
    [Fact]
    public void An_Activity_row_opens_a_menu_that_is_not_part_of_the_row()
    {
        var source = XDocument.Load(Path.Combine(SourceTextFenceTests.DesktopSource(), "Views", "Shared", "ActivityRow.xaml"));
        var parts = source.Descendants().Single(e => e.Name.LocalName == "DataTemplate").Descendants().ToArray();
        Assert.DoesNotContain(parts, e => e.Name.LocalName is nameof(ContextMenu) or nameof(WorkspaceMenuItem));
        // A static reference would build the menu with the row.
        Assert.Equal("{DynamicResource ActivityRowMenu}", (string?)parts.Single(e => e.Name.LocalName == nameof(OverflowMenuButton)).Attribute(nameof(ContextMenu)));
        wpf.Run(app =>
        {
            var row = new ContentControl { ContentTemplate = (DataTemplate)app.FindResource("ActivityRow"),
                Content = new { Title = "Report.txt", OpenPairCommand = System.Windows.Input.ApplicationCommands.Open } };
            var window = new Window { Content = row, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                window.Show(); window.UpdateLayout();
                var more = Assert.Single(XamlSmokeTests.FindVisualChildren<OverflowMenuButton>(row));
                Assert.True(more.IsVisible && more.ActualWidth > 0);
                Invoke(more);
                Assert.True(more.ContextMenu.IsOpen);
                Assert.NotEmpty(more.ContextMenu.Items.OfType<WorkspaceMenuItem>());
                more.ContextMenu.IsOpen = false;
            }
            finally { window.Close(); }
        });
    }

    // The invoke pattern posts the click, so wait until the dispatcher has run it.
    internal static void Invoke(Button button)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
        button.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
}
