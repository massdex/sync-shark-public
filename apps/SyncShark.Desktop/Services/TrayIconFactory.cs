using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using Forms = System.Windows.Forms;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>
/// Tints the executable's own shark icon per tray state, keeping its alpha and caching each state
/// (reused from v0.3.88 TrayStatusIcons, as design section 2.1 says).
/// </summary>
public sealed class TrayIconFactory : IDisposable
{
    private static readonly int[] IconSizes = [16, 20, 24, 32, 40, 48];
    private readonly Dictionary<TrayState, Icon> _icons = [];
    private readonly Icon _original;
    private bool _disposed;

    /// <summary>Loads the original icon once.</summary>
    public TrayIconFactory()
    {
        _original = LoadOriginal();
    }

    /// <summary>The icon for one state, created once and cached.</summary>
    public Icon Get(TrayState state)
    {
        state = state switch { TrayState.Off => TrayState.Paused, TrayState.Refused or TrayState.Unreachable => TrayState.NeedsAttention, _ => state };
        if (!_icons.TryGetValue(state, out var icon))
        {
            icon = Create(state);
            _icons[state] = icon;
        }

        return icon;
    }

    /// <inheritdoc />
    /// <summary>Releases the cached tray icon resources.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }

        _icons.Clear();
        _original.Dispose();
    }

    private Icon Create(TrayState state)
    {
        if (state == TrayState.Watching)
        {
            return (Icon)_original.Clone();
        }

        var frames = IconSizes.Select(size =>
        {
            using var bitmap = Render(state, size);
            using var png = new MemoryStream();
            bitmap.Save(png, ImageFormat.Png);
            return png.ToArray();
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

    private Bitmap Render(TrayState state, int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawIcon(_original, new Rectangle(0, 0, size, size));
        }

        var colour = ColourFor(state);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.A == 0)
                {
                    continue;
                }

                var isKeel = pixel.R > 100 && Math.Abs(pixel.R - pixel.G) < 55;
                var tinted = state == TrayState.Starting && isKeel
                    ? Color.FromArgb(185, 204, 224)
                    : colour;
                bitmap.SetPixel(x, y, Color.FromArgb(pixel.A, tinted));
            }
        }

        return bitmap;
    }

    private static Color ColourFor(TrayState state)
    {
        return state switch
        {
            TrayState.Paused => Color.FromArgb(244, 188, 65),
            TrayState.NeedsAttention =>
                Color.FromArgb(231, 73, 73),
            TrayState.Starting => Color.Black,
            _ => Color.FromArgb(0, 102, 255),
        };
    }

    private static Icon LoadOriginal()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/SyncShark.ico", UriKind.Absolute));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                using var icon = new Icon(stream);
                return (Icon)icon.Clone();
            }
        }
        catch (IOException)
        {
            // Fall through to the executable's associated icon.
        }

        var path = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(path))
        {
            var associated = Icon.ExtractAssociatedIcon(path);
            if (associated is not null)
            {
                using (associated)
                {
                    return (Icon)associated.Clone();
                }
            }
        }

        return (Icon)SystemIcons.Application.Clone();
    }
}
