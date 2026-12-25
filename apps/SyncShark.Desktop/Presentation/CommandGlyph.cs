using System.Windows.Media;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;
using System.Windows;
using System.Windows.Controls;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>A small command glyph that follows its host control's foreground.</summary>
public sealed class CommandGlyph : ContentControl
{
    /// <summary>The glyph name dependency property.</summary>
    public static readonly DependencyProperty IconNameProperty = DependencyProperty.Register(
        nameof(IconName), typeof(string), typeof(CommandGlyph),
        new PropertyMetadata(null, (owner, _) => ((CommandGlyph)owner).Draw()));

    /// <summary>Glyph names other types pass to <see cref="GeometryFor"/>.</summary>
    internal const string BrokenSync = "brokenSync", Paste = "Paste";

    /// <summary>The glyph of this PC.</summary>
    internal static string Device => "computer";

    /// <summary>Only file rows supply this name; Windows resolves its icon without opening the file.</summary>
    public static readonly DependencyProperty FileNameProperty = DependencyProperty.Register(
        nameof(FileName), typeof(string), typeof(CommandGlyph),
        new PropertyMetadata(null, (owner, _) => ((CommandGlyph)owner).Draw()));

    /// <summary>The file name for a Windows association icon.</summary>
    public string? FileName { get => (string?)GetValue(FileNameProperty); set => SetValue(FileNameProperty, value); }

    /// <summary>Creates the glyph control.</summary>
    public CommandGlyph()
    {
        var size = FindResource("GlyphSize");
        SetCurrentValue(WidthProperty, size);
        SetCurrentValue(HeightProperty, size);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = false;
    }

    /// <summary>The glyph's name from <see cref="GeometryFor"/>; nothing is drawn before it is known.</summary>
    public string? IconName
    {
        get => (string?)GetValue(IconNameProperty);
        set => SetValue(IconNameProperty, value);
    }

    // Other names of the shapes that files and folders share with the file families.
    private enum FamilyGlyph { file = FileGroup.Other, folder = FileGroup.Folders }

    /// <summary>The geometry for one command glyph name; an unknown name fails.</summary>
    private static Geometry GeometryFor(string name) => Geometry.Parse(
        global::SyncShark.Core.Contracts.EnumNames.TryExact<FamilyGlyph>(name, out var family) ? GlyphPaths.For((FileGroup)family)
        : GlyphPaths.Named.TryGetValue(name, out var shape) ? shape : throw new ArgumentOutOfRangeException(null, name, null));

    /// <summary>One glyph element that follows its host control's foreground unless a stroke is given.</summary>
    // One function: it picks the one picture for the control, from the file type to the drawn glyph.
    private void Draw()
    {
        var name = IconName;
        if (!string.IsNullOrWhiteSpace(FileName))
        {
            var suffix = System.IO.Path.GetExtension(FileName);
            if (FileTypeIcons.For(suffix) is { } icon)
            {
                Content = new Image { Source = icon };
                return;
            }
            name = FileTypes.FromExtension(suffix).ToString();
        }
        if (string.IsNullOrEmpty(name))
        {
            Content = null;
            return;
        }
        if (name == "dropbox" && TryFindResource("DropboxIconTemplate") is DataTemplate dropbox)
        {
            Content = dropbox.LoadContent();
            return;
        }
        var path = new ShapePath
        {
            Data = GeometryFor(name),
            Width = 24,
            Height = 24,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.None,
        };
        path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding
        {
            Path = new PropertyPath(Control.ForegroundProperty),
            RelativeSource = new System.Windows.Data.RelativeSource(
                System.Windows.Data.RelativeSourceMode.FindAncestor,
                typeof(Control), 1),
        });

        Content = new Viewbox
        {
            Child = new Canvas { Width = 24, Height = 24, Children = { path } },
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }
}
