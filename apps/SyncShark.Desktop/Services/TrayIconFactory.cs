using System.Drawing;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Renders the same status mark as Home at the Windows notification icon size.</summary>
public sealed class TrayIconFactory : IDisposable
{
    // Microsoft "Icons" file format: a 6-byte ICONDIR (reserved 0, type 1 = icon, image count), then one 16-byte ICONDIRENTRY
    // per image (width, height, no palette, reserved, one colour plane, 32 bits per pixel, PNG byte count, PNG offset).
    // WPF device-independent pixels are 1/96 inch.
    private const double DipsPerInch = 96;
    private readonly Dictionary<TrayState, Icon> icons = [];

    /// <summary>Returns the cached icon for the current appearance.</summary>
    public Icon Get(TrayState state)
    {
        if (!icons.TryGetValue(state, out var icon)) icons[state] = icon = Create(state);
        return icon;
    }

    /// <inheritdoc/>
    public void Dispose() => Clear();

    internal void Clear()
    {
        foreach (var icon in icons.Values) icon.Dispose();
        icons.Clear();
    }

    // One frame at the small-icon size Windows reports for this display, the size the notification area draws.
    private static Icon Create(TrayState state)
    {
        var mark = new System.Windows.Controls.ContentPresenter { Content = state,
            ContentTemplate = (DataTemplate)Application.Current.FindResource("StatusMark") };
        var frames = new[] { Forms.SystemInformation.SmallIconSize.Width }.Select(size => {
            var bounds = new System.Windows.Size(size, size);
            mark.Measure(bounds); mark.Arrange(new Rect(bounds)); mark.UpdateLayout();
            var image = new RenderTargetBitmap(size, size, DipsPerInch, DipsPerInch, PixelFormats.Pbgra32);
            image.Render(mark);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var png = new MemoryStream(); encoder.Save(png); return (Size: size, Png: png.ToArray());
        }).ToArray();
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)frames.Length);
            var offset = 6 + 16 * frames.Length;
            foreach (var frame in frames)
            {
                writer.Write((byte)frame.Size);
                writer.Write((byte)frame.Size);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(frame.Png.Length);
                writer.Write(offset);
                offset += frame.Png.Length;
            }

            foreach (var frame in frames)
            {
                writer.Write(frame.Png);
            }
        }

        stream.Position = 0;
        using var icon = new Icon(stream, Forms.SystemInformation.SmallIconSize);
        return (Icon)icon.Clone();
    }

}
