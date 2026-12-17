using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

internal static class WpfPng
{
    internal static void Save(Visual view, int width, int height, string directory, string fileName)
    {
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(directory, fileName));
        png.Save(stream);
    }
}
