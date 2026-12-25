using System.Windows.Media;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Selected and highlighted rows stay readable in each theme.</summary>
[Collection(nameof(WpfCollection))]
public sealed class MarkedRowTests(WpfTestApp wpf)
{
    /// <summary>High contrast draws everything in a marked row in the highlight text; other themes keep each part's own ink.</summary>
    [Theory, InlineData("Light"), InlineData("Dark"), InlineData("Amoled"), InlineData("HighContrast")]
    public void A_marked_row_uses_the_ink_that_belongs_to_its_background(string theme) => wpf.Run(theme, app =>
    {
        // Rows come from a template, as they do on the pages; a sort choice is written as an element.
        var row = (DataTemplate)System.Windows.Markup.XamlReader.Parse(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{Binding}' Style='{DynamicResource Caption}'/></DataTemplate>");
        var list = new ListBox { ItemsSource = new[] { "Muted" }, ItemTemplate = row, SelectedIndex = 0 };
        var choice = new TextBlock { Text = "Name" };
        var sort = new ListBoxItem { Style = (Style)app.FindResource("SortOption"), Content = choice, IsSelected = true };
        var node = new TreeViewItem { Header = "Folder", IsSelected = true };
        var page = new ListBoxItem { Style = (Style)app.FindResource("NavItemStyle"), IsSelected = true };
        var entry = WorkspaceMenuItem.Entry("Open", "folder");
        typeof(MenuItem).GetProperty(nameof(MenuItem.IsHighlighted))!.GetSetMethod(true)!.Invoke(entry, [true]);
        var window = new Window { ShowActivated = false, ShowInTaskbar = false,
            Content = new StackPanel { Children = { list, new TreeView { Items = { node } }, sort, page, entry } } };
        try
        {
            window.Show(); window.UpdateLayout();
            var contrast = theme == "HighContrast";
            Assert.Equal(contrast ? SystemColors.HighlightTextColor : ColorOf("MutedInkBrush"), ColorOf(XamlSmokeTests.FindVisualChildren<TextBlock>(list).Single().Foreground));
            foreach (var text in new Control[] { node, entry }.Select(control => XamlSmokeTests.FindVisualChildren<TextBlock>(control).First()).Append(choice))
                Assert.Equal(contrast ? SystemColors.HighlightTextColor : ColorOf("Ink"), ColorOf(text.Foreground));
            Assert.Equal(contrast ? SystemColors.HighlightTextColor : ColorOf("FocusBrush"), ColorOf(page.Foreground));
            Assert.NotEqual(ColorOf(page.Background), ColorOf(page.Foreground));
        }
        finally { window.Close(); }

        Color ColorOf(object brush) => Assert.IsType<SolidColorBrush>(brush is string key ? app.FindResource(key) : brush).Color;
    });
}
