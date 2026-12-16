using System.Windows.Controls;
using System.Windows.Shapes;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.TestSupport;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class FileGlyphTests(WpfTestApp wpf)
{
    [Theory]
    [InlineData(".unregisteredtestextension", nameof(FileGroup.Other))]
    [InlineData(".txt", nameof(FileGroup.CodeText))]
    [InlineData(".json", nameof(FileGroup.CodeText))]
    public void Association_uses_the_shell_image_otherwise_the_group_drawing(string extension, string group) => wpf.Run(_ => {
        var glyph = new CommandGlyph { FileName = "example" + extension };
        if (CommandGlyph.HasHandler(extension)) {
            Assert.NotNull(Assert.IsType<Image>(glyph.Content).Source);
            return;
        }
        var fallback = Assert.IsType<Viewbox>(glyph.Content);
        var reference = new CommandGlyph {IconName=group};
        Assert.Equal(Shape(reference.Content).Data.ToString(), Shape(fallback).Data.ToString());
        static Path Shape(object content) => Assert.IsType<Path>(Assert.Single(Assert.IsType<Canvas>(Assert.IsType<Viewbox>(content).Child).Children.Cast<object>()));
    });
}
