using System.Threading;
using System.Windows;
using Drawing = System.Drawing;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>R13: flyout placement uses the target monitor's own DPI and reports the native move result.</summary>
public sealed class TrayPlacementTests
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
        var result = RunOnSta(() => Massdex.SyncShark.Desktop.Services.TrayPlacement.Place(
            new Window { Width = 408, Height = 520 }, (_, _, _) => false));

        Assert.False(result.Result);
        Assert.Null(result.Failure);
    }

    [Fact]
    public void An_accepted_native_move_reports_the_handle_and_position()
    {
        IntPtr? handle = null;
        int? x = null;
        int? y = null;
        var result = RunOnSta(() => Massdex.SyncShark.Desktop.Services.TrayPlacement.Place(
            new Window { Width = 408, Height = 520 }, (windowHandle, left, top) =>
            {
                handle = windowHandle;
                x = left;
                y = top;
                return true;
            }));

        Assert.True(result.Result);
        Assert.NotNull(handle);
        Assert.True(handle != IntPtr.Zero);
        Assert.NotNull(x);
        Assert.NotNull(y);
    }

    private static (bool Result, Exception? Failure) RunOnSta(Func<bool> action)
    {
        var result = false;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return (result, failure);
    }
}
