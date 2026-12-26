using System.Windows.Media;
using System.Windows.Shapes;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>File rows show the Windows icon of their type, or the drawing of their file group.</summary>
[Collection(nameof(WpfCollection))]
public sealed class FileGlyphTests(WpfTestApp wpf)
{
    /// <summary>Each extension belongs to one group, and the group has its own drawing.</summary>
    [Theory]
    [InlineData(".unregisteredtestextension", nameof(FileGroup.Other))]
    [InlineData(".txt", nameof(FileGroup.CodeText))]
    [InlineData(".json", nameof(FileGroup.CodeText))]
    public void An_extension_has_its_groups_drawing(string extension, string group) => wpf.Run(_ => {
        Assert.Equal(group, FileTypes.FromExtension(extension).ToString());
        Assert.Equal(Geometry.Parse(GlyphPaths.For(Enum.Parse<FileGroup>(group))).ToString(), Drawing(new CommandGlyph { IconName = group }));
    });

    /// <summary>Windows supplies the icon of an extension it has an app for; any other extension shows its group's drawing.</summary>
    [Fact]
    public void Association_uses_the_shell_image_otherwise_the_group_drawing() => wpf.Run(_ => {
        const string registered = ".txt", unregistered = ".unregisteredtestextension";
        Assert.Null(FileTypeIcons.For(unregistered));
        Assert.Equal(Drawing(new CommandGlyph { IconName = nameof(FileGroup.Other) }), Drawing(new CommandGlyph { FileName = "example" + unregistered }));
        var icon = Assert.IsAssignableFrom<ImageSource>(FileTypeIcons.For(registered));
        Assert.Same(icon, Assert.IsType<Image>(new CommandGlyph { FileName = "example" + registered }.Content).Source);
    });

    /// <summary>One question for each file type, also when the answer is that it has no icon.</summary>
    [Fact]
    public void A_type_without_an_icon_is_asked_for_once() => wpf.Run(_ => {
        var asked = new List<string>();
        ImageSource? None(string extension) { asked.Add(extension); return null; }
        foreach (var extension in new[] { ".typeaskedonce", ".typeaskedonce", ".TYPEASKEDONCE" }) Assert.Null(FileTypeIcons.For(extension, None));
        Assert.Equal([".typeaskedonce"], asked);
    });

    /// <summary>A known extension without an app of its own shows the drawing of its group, not the one for other files. Which types have an app
    /// differs from PC to PC, so several are asked and one at least has to fall back.</summary>
    [Fact]
    public void A_known_extension_without_an_app_shows_its_groups_drawing() => wpf.Run(_ => {
        var fallbacks = 0;
        foreach (var extension in new[] { ".json", ".toml", ".hpp", ".tgz", ".numbers", ".pages", ".opus" })
        {
            var glyph = new CommandGlyph { FileName = "example" + extension };
            if (glyph.Content is Image image) { Assert.NotNull(image.Source); continue; }
            Assert.Equal(Drawing(new CommandGlyph { IconName = FileTypes.FromExtension(extension).ToString() }), Drawing(glyph));
            fallbacks++;
        }
        Assert.NotEqual(0, fallbacks);
    });

    private static string Drawing(CommandGlyph glyph) =>
        Assert.IsType<Path>(Assert.Single(Assert.IsType<Canvas>(Assert.IsType<Viewbox>(glyph.Content).Child).Children.Cast<object>())).Data.ToString();
}
