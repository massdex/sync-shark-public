using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Tests.Views;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Saves what a view shows as a picture, with %USERPROFILE% in the place of the real profile folder.</summary>
internal static class WpfPng
{
    internal static void Save(Visual view, int width, int height, string directory, string fileName, double scale = 1)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var real = XamlSmokeTests.FindVisualChildren<TextBlock>(view).Where(block => block.Text.Contains(home, StringComparison.OrdinalIgnoreCase))
            .Select(block => (Block: block, block.Text)).ToArray();
        // A new text would end the parts of a composed one, and a box would hand it on to its data.
        Assert.All(real, shown => Assert.DoesNotContain(LogicalTreeHelper.GetChildren(shown.Block).Cast<object>(), part => part is not string));
        Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<TextBox>(view), box => box.Text.Contains(home, StringComparison.OrdinalIgnoreCase));
        try
        {
            foreach (var (block, text) in real) Show(block, text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase));
            var image = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            image.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(Path.Combine(directory, fileName));
            png.Save(stream);
        }
        finally
        {
            foreach (var (block, text) in real) Show(block, text);
        }

        // Keeps the binding of the text.
        void Show(TextBlock block, string text)
        {
            block.SetCurrentValue(TextBlock.TextProperty, text);
            ((UIElement)view).UpdateLayout();
        }
    }
}
