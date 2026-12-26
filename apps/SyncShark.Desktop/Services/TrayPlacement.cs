using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>
/// Places the flyout at the bottom-right of the cursor monitor in that monitor's physical pixel space,
/// using the monitor's own DPI rather than the window's previous DPI.
/// </summary>
public static class TrayPlacement
{
    private const uint MonitorDefaultToNearest = 2;
    private const int MonitorDpiEffective = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    /// <summary>Computes the physical top-left for a DIP-sized window in a monitor's work area.</summary>
    public static (int X, int Y) Compute(Drawing.Rectangle workingArea, double scaleX, double scaleY,
        double widthDips, double heightDips)
    {
        var physicalWidth = (int)Math.Ceiling(widthDips * scaleX);
        var physicalHeight = (int)Math.Ceiling(heightDips * scaleY);
        return (workingArea.Right - physicalWidth, workingArea.Bottom - physicalHeight);
    }

    /// <summary>Moves the window before or after it is shown; returns whether Windows accepted the move.</summary>
    public static bool Place(Window window)
    {
        return Place(window, (handle, x, y) => SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate));
    }

    /// <summary>Test seam: the same placement with the native move injected.</summary>
    internal static bool Place(Window window, Func<IntPtr, int, int, bool> move)
    {
        var cursor = Forms.Cursor.Position;
        var screen = Forms.Screen.FromPoint(cursor);
        var (scaleX, scaleY) = Scale(cursor);
        var (x, y) = Compute(screen.WorkingArea, scaleX, scaleY, window.Width, window.Height);
        var handle = new WindowInteropHelper(window).EnsureHandle();
        return move(handle, x, y);
    }

    /// <summary>The present scaling of the monitor at a point; the primary monitor holds the point (0, 0).</summary>
    internal static (double X, double Y) Scale(Drawing.Point at)
    {
        try
        {
            var monitor = MonitorFromPoint(new Point32(at.X, at.Y), MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, MonitorDpiEffective, out var dpiX, out var dpiY) == 0)
                return (dpiX / TrayIconFactory.DipsPerInch, dpiY / TrayIconFactory.DipsPerInch);
        }
        catch (DllNotFoundException)
        {
            // The 96-DPI fallback is exact on a single-scale desktop.
        }
        catch (EntryPointNotFoundException)
        {
            // Same fallback on a system without the per-monitor DPI API.
        }

        return (1, 1);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point32 point, uint flags);

    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy,
        uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        internal Point32(int x, int y)
        {
            X = x;
            Y = y;
        }

        internal int X;
        internal int Y;
    }
}
