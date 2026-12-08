using System.Drawing;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Renders the same status mark as Home at Windows notification icon sizes.</summary>
public sealed class TrayIconFactory : IDisposable
{
    private static readonly int[] IconSizes = [16, 20, 24, 32, 40, 48];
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

    private static Icon Create(TrayState state)
    {
        var mark = new System.Windows.Controls.ContentPresenter { Content = state,
            ContentTemplate = (DataTemplate)Application.Current.FindResource("StatusMark") };
        if (state == TrayState.Working) mark.Resources["PausedBrush"] = StatusColour.TrayWorking;
        var frames = IconSizes.Select(size => {
            var bounds = new System.Windows.Size(size, size);
            mark.Measure(bounds); mark.Arrange(new Rect(bounds)); mark.UpdateLayout();
            var image = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            image.Render(mark);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var png = new MemoryStream(); encoder.Save(png); return png.ToArray();
        }).ToArray();
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)frames.Length);
            var offset = 6 + 16 * frames.Length;
            for (var index = 0; index < frames.Length; index++)
            {
                writer.Write((byte)IconSizes[index]);
                writer.Write((byte)IconSizes[index]);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(frames[index].Length);
                writer.Write(offset);
                offset += frames[index].Length;
            }

            foreach (var frame in frames)
            {
                writer.Write(frame);
            }
        }

        stream.Position = 0;
        using var icon = new Icon(stream, Forms.SystemInformation.SmallIconSize);
        return (Icon)icon.Clone();
    }

}
