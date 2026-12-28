using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Massdex.SyncShark.Desktop.Views.Shell;

/// <summary>The one window shell. Closing hides it to the tray; only Quit ends the Desktop.</summary>
public partial class MainWindow : Window
{
    /// <summary>Creates the window.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        StateChanged += (_,_)=>UpdatePageVisibility(); IsVisibleChanged += (_,_)=>UpdatePageVisibility(); DataContextChanged += (_,_)=>UpdatePageVisibility();
    }

    // The session's display going off or on, a DWORD that is 0 when off: learn.microsoft.com/windows/win32/power/power-setting-guids
    private static readonly Guid SessionDisplayStatus = new(0x2B84C20E, 0xAD23, 0x4DDF, 0x93, 0xDB, 0x05, 0xFF, 0xBD, 0x7E, 0xFC, 0xA5);
    private const int WmPowerBroadcast = 0x0218, PbtPowerSettingChange = 0x8013; // WinUser.h

    /// <summary>Asks Windows to tell this window when the display goes off or on.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this)!;
        source.AddHook(OnMessage);
        var setting = SessionDisplayStatus;
        // Never unregistered: the window lives as long as the process.
        if (RegisterPowerSettingNotification(source.Handle, ref setting, 0) == 0)
            global::SyncShark.Cli.Shared.LogFiles.Report(nameof(MainWindow), new Win32Exception());
    }

    private nint OnMessage(nint window, int message, nint kind, nint data, ref bool handled)
    {
        // The value follows the setting's GUID and the DWORD with the value's length.
        if (message == WmPowerBroadcast && kind == PbtPowerSettingChange && Marshal.PtrToStructure<Guid>(data) == SessionDisplayStatus &&
            DataContext is ViewModels.ShellViewModel shell)
            shell.Runs.Devices.SetScreen(Marshal.ReadInt32(data, Marshal.SizeOf<Guid>() + sizeof(uint)) != 0);
        return 0;
    }

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid setting, uint flags);

    private void UpdatePageVisibility() { if(DataContext is ViewModels.ShellViewModel shell) shell.WindowShown(IsVisible && WindowState!=WindowState.Minimized); }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeWindow(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void ToggleSidebar(object sender, RoutedEventArgs e) {
        var collapsed = (GridLength)FindResource("CollapsedRailColumn");
        bool collapse = Sidebar.Width.Value > collapsed.Value;
        Sidebar.Width = collapse ? collapsed : (GridLength)FindResource("ExpandedRailColumn");
        Rail.Tag = collapse ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Application.Current is App app && !app.IsQuitting)
        {
            e.Cancel = true;
            if (DataContext is ViewModels.ShellViewModel shell) shell.HideWindow.Execute((Action)Hide);
            else Hide();
        }
    }
}
