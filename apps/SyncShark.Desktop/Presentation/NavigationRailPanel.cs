using System.Windows;
using System.Windows.Controls;


namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>Anchors account and preference navigation below the workspace destinations.</summary>
public sealed class NavigationRailPanel : Panel
{
    /// <inheritdoc/>
    protected override Size MeasureOverride(Size available)
    {
        double height = 0, width = 0;
        foreach (UIElement item in InternalChildren)
        {
            item.Measure(new Size(available.Width, double.PositiveInfinity));
            height += item.DesiredSize.Height;
            width = Math.Max(width, item.DesiredSize.Width);
        }
        return new Size(width, height);
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size size)
    {
        double top = 0, bottom = size.Height;
        var pinned = new List<FrameworkElement>();
        foreach (FrameworkElement item in InternalChildren)
        {
            if (Pinned(item)) pinned.Add(item);
            else { item.Arrange(new Rect(0, top, size.Width, item.DesiredSize.Height)); top += item.DesiredSize.Height; }
        }
        for (var i = pinned.Count - 1; i >= 0; i--)
        {
            var item = pinned[i]; bottom -= item.DesiredSize.Height;
            item.Arrange(new Rect(0, bottom, size.Width, item.DesiredSize.Height));
        }
        return size;
    }

    private static bool Pinned(FrameworkElement item) => Enum.TryParse<NavGlyph>(item.Tag as string, out var glyph) && glyph is NavGlyph.cloud or NavGlyph.settings;
}
