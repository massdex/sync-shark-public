using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.Tests.Presentation;

/// <summary>What a command glyph draws for a file name and for an icon name.</summary>
[Collection(nameof(WpfCollection))]
public sealed class CommandGlyphTests(WpfTestApp wpf)
{
    /// <summary>Rows of one file type share the image that Windows gave once.</summary>
    [Fact]
    public void Files_of_one_type_share_one_Windows_icon() => wpf.Run(_ =>
    {
        const string type = ".txt";
        var first = Assert.IsType<Image>(new CommandGlyph { FileName = "First" + type }.Content);
        var second = Assert.IsType<Image>(new CommandGlyph { FileName = "Second" + type.ToUpperInvariant() }.Content);
        Assert.Same(first.Source, second.Source);
    });

    /// <summary>A name without a drawing is an error, not another icon; no name draws nothing.</summary>
    [Fact]
    public void An_unknown_icon_name_is_refused() => wpf.Run(_ =>
    {
        Assert.Null(new CommandGlyph().Content);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CommandGlyph { IconName = "not-an-icon" });
    });
}
