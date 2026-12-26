using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Renders the same status mark as Home at the Windows notification icon size.</summary>
public sealed class TrayIconFactory : IDisposable
{
    // WPF device-independent pixels are 1/96 inch.
    internal const double DipsPerInch = 96;
    private const int SmallIconWidth = 49; // SM_CXSMICON, winuser.h
    private readonly Dictionary<(TrayState, int), Icon> icons = [];

    /// <summary>Returns the icon for the current appearance at the present scaling of the primary monitor, whose taskbar shows it.</summary>
    public Icon Get(TrayState state) => Get(state, TrayPlacement.Scale(System.Drawing.Point.Empty).X);

    /// <summary>Returns the cached icon at a scaling.</summary>
    internal Icon Get(TrayState state, double scale)
    {
        // Windows gives the plain small-icon size for the scaling at sign-in, not for the present one.
        var size = GetSystemMetricsForDpi(SmallIconWidth, (uint)Math.Round(scale * DipsPerInch));
        if (!icons.TryGetValue((state, size), out var icon)) icons[(state, size)] = icon = Create(state, size);
        return icon;
    }

    /// <inheritdoc/>
    public void Dispose() => Clear();

    internal void Clear()
    {
        foreach (var icon in icons.Values) icon.Dispose();
        icons.Clear();
    }

    // One frame at the size the notification area draws.
    private static Icon Create(TrayState state, int size)
    {
        var mark = new System.Windows.Controls.ContentPresenter { Content = state,
            ContentTemplate = (DataTemplate)Application.Current.FindResource("StatusMark") };
        var bounds = new System.Windows.Size(size, size);
        mark.Measure(bounds);
        mark.Arrange(new Rect(bounds));
        mark.UpdateLayout();
        var image = new RenderTargetBitmap(size, size, DipsPerInch, DipsPerInch, PixelFormats.Pbgra32);
        image.Render(mark);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var png = new MemoryStream();
        encoder.Save(png);
        using var stream = new MemoryStream();
        // Microsoft "Icons" file format: a 6-byte ICONDIR (reserved 0, type 1 = icon, image count), then one 16-byte ICONDIRENTRY
        // per image (width, height, no palette, reserved, one colour plane, 32 bits per pixel, PNG byte count, PNG offset).
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)1);
            writer.Write((byte)size);
            writer.Write((byte)size);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(checked((int)png.Length));
            writer.Write(checked((int)stream.Position + sizeof(int)));
            png.WriteTo(stream);
        }

        stream.Position = 0;
        using var icon = new Icon(stream, size, size);
        return (Icon)icon.Clone();
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
