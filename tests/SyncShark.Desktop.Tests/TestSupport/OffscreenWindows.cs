using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>
/// Keeps every top-level window, menu, popup and tooltip the UI thread shows to the right of all monitors and never
/// activated, so a test run never covers or takes focus from the user's screen. It works at the Win32 layer because
/// WPF itself moves a popup back onto the nearest monitor whatever its placement.
/// </summary>
internal static class OffscreenWindows
{
    private const int CbtHook = 5, CbtActivate = 5, AfterMessageHook = 12, StyleIndex = -16, ChildStyle = 0x40000000;
    private const int VirtualScreenLeft = 76, VirtualScreenWidth = 78;
    private const uint Create = 0x0001, PosChanging = 0x0046, PosChanged = 0x0047, NcDestroy = 0x0082, NoMove = 0x2;
    private static readonly HookProc OnCbt = Cbt, OnAfterMessage = AfterMessage;
    private static readonly SubclassProc OnMessage = Message;

    /// <summary>Every screen rectangle, in device pixels, that a window or popup took while visible.</summary>
    internal static List<Rectangle> Shown { get; } = [];

    /// <summary>Installs the hooks on the calling thread; call it before that thread creates a window.</summary>
    internal static void Install()
    {
        foreach (var (hook, proc) in new[] { (CbtHook, OnCbt), (AfterMessageHook, OnAfterMessage) })
            if (SetWindowsHookEx(hook, proc, IntPtr.Zero, GetCurrentThreadId()) == IntPtr.Zero) throw new Win32Exception();
    }

    /// <summary>Whether a rectangle touches any monitor.</summary>
    internal static bool OnAnyScreen(Rectangle rect) => System.Windows.Forms.Screen.AllScreens.Any(screen => screen.Bounds.IntersectsWith(rect));

    private static IntPtr Cbt(int code, IntPtr wParam, IntPtr lParam) =>
        code == CbtActivate ? 1 : CallNextHookEx(IntPtr.Zero, code, wParam, lParam); // a nonzero answer refuses activation

    // Subclass once WM_CREATE has returned: WPF installs its own window procedure during creation and drops any earlier one.
    private static IntPtr AfterMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        var sent = Marshal.PtrToStructure<AfterMessageInfo>(lParam);
        if (sent.Message == Create && (GetWindowLong(sent.Hwnd, StyleIndex) & ChildStyle) == 0) SetWindowSubclass(sent.Hwnd, OnMessage, UIntPtr.Zero, UIntPtr.Zero);
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static IntPtr Message(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (message == PosChanging) MoveRightOfScreens(hwnd, lParam);
        else if (message == PosChanged && IsWindowVisible(hwnd) && GetWindowRect(hwnd, out var now)) Shown.Add(Rectangle.FromLTRB(now.Left, now.Top, now.Right, now.Bottom));
        else if (message == NcDestroy) RemoveWindowSubclass(hwnd, OnMessage, UIntPtr.Zero);
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    // Every move, size and show passes here before it happens, so the window is never drawn on a monitor.
    private static void MoveRightOfScreens(IntPtr hwnd, IntPtr lParam)
    {
        var pos = Marshal.PtrToStructure<WindowPos>(lParam);
        GetWindowRect(hwnd, out var now);
        var right = GetSystemMetrics(VirtualScreenLeft) + GetSystemMetrics(VirtualScreenWidth);
        if (((pos.Flags & NoMove) != 0 ? now.Left : pos.X) >= right) return;
        if ((pos.Flags & NoMove) != 0) pos.Y = now.Top;
        pos.X = right;
        pos.Flags &= ~NoMove;
        Marshal.StructureToPtr(pos, lParam, false);
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct AfterMessageInfo { public IntPtr Result, LParam, WParam; public uint Message; public IntPtr Hwnd; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos { public IntPtr Hwnd, InsertAfter; public int X, Y, Width, Height; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int hook, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
