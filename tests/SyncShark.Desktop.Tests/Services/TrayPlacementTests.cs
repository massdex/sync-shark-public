using Massdex.SyncShark.Desktop.Tests.TestSupport;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>R13: flyout placement uses the target monitor's own DPI and reports the native move result.</summary>
[Collection(nameof(WpfCollection))]
public sealed class TrayPlacementTests(WpfTestApp wpf)
{
    [Fact]
    public void A_hundred_percent_monitor_uses_its_physical_work_area()
    {
        var area = new Drawing.Rectangle(0, 0, 1920, 1080);

        var (x, y) = Massdex.SyncShark.Desktop.Services.TrayPlacement.Compute(area, 1.0, 1.0, 408, 520);

        Assert.Equal(1512, x);
        Assert.Equal(560, y);
    }

    [Fact]
    public void A_scaled_secondary_monitor_uses_its_origin_and_scale()
    {
        var area = new Drawing.Rectangle(1920, 0, 1920, 1080);

        var (x, y) = Massdex.SyncShark.Desktop.Services.TrayPlacement.Compute(area, 1.5, 1.5, 408, 520);

        Assert.Equal(3228, x);
        Assert.Equal(300, y);
    }

    [Fact]
    public void A_refused_native_move_is_not_reported_as_placed()
    {
        WithWindow(window => Assert.False(Massdex.SyncShark.Desktop.Services.TrayPlacement.Place(
            window, (_, _, _) => false)));
    }

    [Fact]
    public void An_accepted_native_move_reports_the_handle_and_position()
    {
        WithWindow(window =>
        {
            var cursor = Forms.Cursor.Position;
            var work = Forms.Screen.FromPoint(cursor).WorkingArea;
            Assert.Equal(0, GetDpiForMonitor(MonitorFromPoint(cursor, 2), 0, out var dpiX, out var dpiY));
            Assert.True(Massdex.SyncShark.Desktop.Services.TrayPlacement.Place(window, (handle, left, top) =>
            {
                Assert.NotEqual(IntPtr.Zero, handle);
                Assert.Equal(new WindowInteropHelper(window).Handle, handle);
                Assert.Equal(work.Right - (int)Math.Ceiling(window.Width * dpiX / 96), left);
                Assert.Equal(work.Bottom - (int)Math.Ceiling(window.Height * dpiY / 96), top);
                return true;
            }));
        });
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Drawing.Point point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    private void WithWindow(Action<Window> test) => wpf.Run(_ =>
    {
        var window = new Window { Width = 408, Height = 520 };
        try { test(window); }
        finally { window.Close(); }
    });
}
