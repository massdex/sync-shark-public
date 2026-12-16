using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Tests.TestSupport;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Exercises the themed controls through input confined to the fixture windows.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ControlContrastTests(WpfTestApp wpf)
{
    // WPF has no public coordinate-bearing mouse event. Feed its input pipeline a move in the
    // fixture's client area instead of moving the system cursor or forcing IsMouseOver.
    private static void MoveMouse(FrameworkElement target)
    {
        Type InputType(string name) => typeof(Mouse).Assembly.GetType("System.Windows.Input." + name, true)!;
        object Create(string type, params object[] args) => Activator.CreateInstance(InputType(type),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, args, null)!;
        var source = (HwndSource)PresentationSource.FromVisual(target);
        var p = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), (Window)source.RootVisual);
        p = source.CompositionTarget.TransformToDevice.Transform(p);
        var report = Create("RawMouseInputReport", Enum.Parse(InputType("InputMode"), "Foreground"), Environment.TickCount,
            source, Enum.Parse(InputType("RawMouseActions"), "Activate, AbsoluteMove"), (int)p.X, (int)p.Y, 0, nint.Zero);
        var input = (InputEventArgs)Create("InputReportEventArgs", Mouse.PrimaryDevice, report);
        input.RoutedEvent = (RoutedEvent)typeof(InputManager).GetField("PreviewInputReportEvent", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        InputManager.Current.ProcessInput(input);
    }

    /// <summary>Checks the actual painted glyph and text, not just their control palette.</summary>
    [Theory, InlineData("Light"), InlineData("Dark"), InlineData("HighContrast")]
    public void Checked_hover_and_highlighted_choice_keep_their_ink(string theme) => wpf.Run(app =>
    {
        var themes = app.Resources.MergedDictionaries; var prior = themes[0];
        var window = new Window { SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            themes[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
            var tree = new TreeView { Items = { new TreeViewItem { IsExpanded = false, Header = "Folder", Items = { "Child" } } } };
            var choices = new ComboBox { Items = { "First", "Second" }, SelectedIndex = 0 };
            var panel = new StackPanel { Children = { tree, choices }, Width = 180, Background = (Brush)app.FindResource("Canvas") };
            window.Content = panel; window.Show(); window.UpdateLayout();
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var toggle = XamlSmokeTests.FindVisualChildren<ToggleButton>(tree).First();
            ((IToggleProvider)new ToggleButtonAutomationPeer(toggle)).Toggle(); window.UpdateLayout();
            MoveMouse(toggle);
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.Loaded);
            panel.UpdateLayout();
            Assert.True(toggle.IsChecked, "Expanded tree"); Assert.True(toggle.IsMouseOver, "Hover hit the expanded toggle");
            var stroke = Assert.Single(XamlSmokeTests.FindVisualChildren<System.Windows.Shapes.Path>(toggle)).Stroke;
            FolderChangesRenderTests.PictureFile(panel, "Expanded-folder-hover", theme);
            Assert.Equal(ColorOf(app.FindResource("HoverSurface")), ColorOf(toggle.Background));
            Assert.Equal(ColorOf(app.FindResource(theme == "HighContrast" ? "SelectedInk" : "FocusBrush")), ColorOf(stroke));
            Assert.NotEqual(ColorOf(toggle.Background), ColorOf(stroke));

            ((IExpandCollapseProvider)new ComboBoxAutomationPeer(choices)).Expand(); window.UpdateLayout();
            var row = (ComboBoxItem)choices.ItemContainerGenerator.ContainerFromIndex(1);
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            choices.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(choices), Environment.TickCount, Key.End) { RoutedEvent = Keyboard.KeyDownEvent });
            row.UpdateLayout(); Assert.True(row.IsHighlighted, $"Open={choices.IsDropDownOpen}, selected={choices.SelectedIndex}, row visible={row.IsVisible}"); Assert.False(row.IsSelected);
            var text = Assert.Single(XamlSmokeTests.FindVisualChildren<TextBlock>(row));
            var chrome = (Border)row.Template.FindName("ItemChrome", row);
            FolderChangesRenderTests.PictureFile((FrameworkElement)PresentationSource.FromVisual(row).RootVisual, "Highlighted-choice", theme);
            Assert.Equal(ColorOf(app.FindResource("HoverSurface")), ColorOf(chrome.Background));
            Assert.Equal(ColorOf(app.FindResource("SelectedInk")), ColorOf(text.Foreground));
            Assert.NotEqual(ColorOf(chrome.Background), ColorOf(text.Foreground));
        }
        finally { window.Close(); themes[0] = prior; }
    });

    /// <summary>Both destructive choices retain their warning ink right up to the click.</summary>
    [Theory, InlineData("Light"), InlineData("Dark"), InlineData("Amoled"), InlineData("HighContrast")]
    public void Destructive_confirmation_hover_keeps_its_warning(string theme) => wpf.Run(app =>
    {
        var themes = app.Resources.MergedDictionaries; var prior = themes[0];
        var window = new Massdex.SyncShark.Desktop.Views.Dialogs.ConfirmWindow(new("Remove", "Remove this item?", "Remove", "Cancel", true, "Discard", true)) { ShowActivated = false };
        try
        {
            themes[0] = new ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
            window.Show(); window.UpdateLayout();
            window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            foreach (var button in new[] { window.Footer.ConfirmButton, window.Footer.AlternateButton })
            {
                MoveMouse(button);
                window.Dispatcher.Invoke(() => {}, System.Windows.Threading.DispatcherPriority.Loaded);
                window.UpdateLayout(); Assert.True(button.IsMouseOver);
                FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, "Destructive-" + button.Name, theme);
                var stroke = Assert.Single(XamlSmokeTests.FindVisualChildren<System.Windows.Shapes.Path>(button)).Stroke;
                Assert.Equal(ColorOf(app.FindResource(theme == "HighContrast" ? "SelectedInk" : "AttentionBrush")), ColorOf(stroke));
                Assert.Equal(ColorOf(app.FindResource("HoverSurface")), ColorOf(button.Background));
                Assert.NotEqual(ColorOf(button.Background), ColorOf(stroke));
            }
        }
        finally { window.Close(); themes[0] = prior; }
    });

    private static Color ColorOf(object brush) => Assert.IsType<SolidColorBrush>(brush).Color;
}
