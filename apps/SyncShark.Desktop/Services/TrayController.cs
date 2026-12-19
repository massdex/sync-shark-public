using Massdex.SyncShark.Desktop.Presentation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.ComponentModel;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Tray;
using Massdex.SyncShark.Desktop.Views.Tray;
using Forms = System.Windows.Forms;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>
/// The one tray: a single NotifyIcon, one flyout and one state derivation (design section 2.2 R1). The
/// menu rebuilds from the same view model the window uses, deferred while the menu is open (R3, R7-R13).
/// </summary>
public sealed class TrayController : IDisposable
{
    // .NET 10's System.Windows.Forms.NotifyIcon.Text setter rejects a tooltip longer than 127 characters (verified on
    // 10.0.15; the platform exposes no public constant for this limit, so the value is stated here from that source).
    private const int MaxTooltipLength = 127;
    private readonly TrayViewModel _viewModel;
    private readonly TrayIconFactory _icons = new();
    private readonly ThemeService _themes;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.Timer _singleClick = new();
    private ContextMenu? _menu;
    private TrayFlyoutWindow? _flyout;
    private (System.Drawing.Point Position, int Time)? _dismissedPress;
    private bool _closeOnClick;
    private bool _disposed;

    /// <summary>Creates the tray for one view model.</summary>
    public TrayController(TrayViewModel viewModel, ThemeService themes)
    {
        _viewModel = viewModel;
        _themes = themes;
        _themes.AppearanceChanged += OnAppearanceChanged;
        _notifyIcon = new Forms.NotifyIcon
        {
            Visible = true,
        };
        _singleClick.Tick += OnSingleClickTick;
        _notifyIcon.MouseDown += OnMouseDown;
        _notifyIcon.MouseClick += OnMouseClick;
        _notifyIcon.MouseDoubleClick += OnMouseDoubleClick;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateTray();
    }

    /// <inheritdoc />
    /// <summary>Unsubscribes tray events and disposes the menu, icon, and flyout.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _themes.AppearanceChanged -= OnAppearanceChanged;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        if (_menu != null) _menu.IsOpen = false;
        _notifyIcon.MouseDown -= OnMouseDown;
        _notifyIcon.MouseClick -= OnMouseClick;
        _notifyIcon.MouseDoubleClick -= OnMouseDoubleClick;
        _singleClick.Stop();
        _singleClick.Tick -= OnSingleClickTick;
        _singleClick.Dispose();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icons.Dispose();
        _flyout?.Close();
        _flyout = null;
    }

    private void OnMouseDoubleClick(object? sender, Forms.MouseEventArgs e) => MouseDoubleClick(e.Button);

    /// <summary>Cancels a pending single click and opens the desktop on a left double-click.</summary>
    public void MouseDoubleClick(Forms.MouseButtons button)
    {
        if (button != Forms.MouseButtons.Left) return;
        _singleClick.Stop();
        _flyout?.Hide();
        _viewModel.OpenSyncSharkCommand.Execute(null);
    }

    private void OnMouseDown(object? sender, Forms.MouseEventArgs e) => MouseDown(e.Button);

    /// <summary>Records whether the press dismissed the flyout before the click arrives.</summary>
    public void MouseDown(Forms.MouseButtons button)
    {
        if (button == Forms.MouseButtons.Left)
        {
            // Explorer can take focus on button-down before it delivers that press to NotifyIcon.
            _closeOnClick = _flyout?.IsVisible == true || (_dismissedPress is {} press &&
                press.Position == Forms.Cursor.Position && Math.Abs((long)unchecked(GetMessageTime() - press.Time)) <= Forms.SystemInformation.DoubleClickTime);
        }
        _dismissedPress = null;
    }

    private void OnMouseClick(object? sender, Forms.MouseEventArgs e) => MouseClick(e.Button);

    /// <summary>Shows the menu, dismisses the flyout or arms a single click on the UI thread.</summary>
    public void MouseClick(Forms.MouseButtons button)
    {
        if (button == Forms.MouseButtons.Right)
        {
            _singleClick.Stop();
            if (_menu != null) _menu.IsOpen = false;
            _menu = BuildMenu(_viewModel);
            _menu.Placement = PlacementMode.MousePoint;
            _menu.IsOpen = true;
            if (PresentationSource.FromVisual(_menu) is HwndSource source) SetForegroundWindow(source.Handle);
            return;
        }
        if (button != Forms.MouseButtons.Left)
        {
            return;
        }

        if (_closeOnClick)
        {
            _singleClick.Stop();
            _flyout?.Hide();
            return;
        }

        // Activating the flyout on the first click would dismiss the Windows overflow tray before the second.
        _singleClick.Interval = Forms.SystemInformation.DoubleClickTime;
        _singleClick.Start();
    }

    private void OnSingleClickTick(object? sender, EventArgs e) => ExpireSingleClick();

    /// <summary>Shows the flyout on the UI thread only if a single click is still pending.</summary>
    public void ExpireSingleClick()
    {
        if (!_singleClick.Enabled) return;
        _singleClick.Stop();
        if (_flyout == null)
        {
            _flyout = new TrayFlyoutWindow { DataContext = _viewModel };
            _flyout.Deactivated += (_, _) => {
                _dismissedPress = Forms.Control.MouseButtons.HasFlag(Forms.MouseButtons.Left) ? (Forms.Cursor.Position, GetMessageTime()) : null;
                _flyout?.Hide();
            };
            _flyout.Closed += (_, _) => _flyout = null;
        }
        _flyout.ShowNearCursor();
    }

    [DllImport("user32.dll")]
    private static extern int GetMessageTime();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TrayViewModel.State) or nameof(TrayViewModel.Tooltip))
        {
            UpdateTray();
        }

    }

    private void OnAppearanceChanged()
    {
        _icons.Clear();
        UpdateTray();
    }

    private void UpdateTray()
    {
        _notifyIcon.Icon = _icons.Get(_viewModel.State);
        _notifyIcon.Text = _viewModel.Tooltip.Length > MaxTooltipLength
            ? _viewModel.Tooltip[..MaxTooltipLength]
            : _viewModel.Tooltip;
    }

    internal static ContextMenu BuildMenu(TrayViewModel model)
    {
        var menu = WorkspaceMenuItem.Menu();
        WorkspaceMenuItem Info(string label, string glyph) { var item = WorkspaceMenuItem.Entry(label, glyph); item.IsEnabled = false; return item; }
        menu.Items.Add(Info(model.MenuStateLine, "info"));
        menu.Items.Add(new Separator());
        foreach (var pair in model.Pairs)
        {
            var root = WorkspaceMenuItem.Entry(pair.MenuLabel, "folder");
            root.Items.Add(Info(pair.LastRepairLine, "history"));
            root.Items.Add(Info(pair.WaitingText, "history"));
            root.Items.Add(Info(pair.NoticeText, "attention"));
            var cancel = pair.Status.CanCancelRepair;
            var repair = WorkspaceMenuItem.Entry(DesktopText.Get(cancel ? "Cancel" : "RunKindRepair"), cancel ? "close" : "sync", model.SyncNowPair, pair);
            if (!cancel) repair.ToolTip = model.DisabledReason;
            root.Items.Add(repair);
            menu.Items.Add(root);
        }
        menu.Items.Add(new Separator());
        var pause = WorkspaceMenuItem.Entry(model.PauseResumeText, model.PauseResumeGlyph, model.PauseResumeCommand);
        pause.IsEnabled = model.CanAct; pause.ToolTip = model.DisabledReason; menu.Items.Add(pause);
        var sync = WorkspaceMenuItem.Entry(model.SyncAllText, "sync", model.SyncAllCommand);
        sync.ToolTip = model.DisabledReason; menu.Items.Add(sync);
        menu.Items.Add(WorkspaceMenuItem.Entry(DesktopText.Get("OpenSyncShark"), "home", model.OpenSyncSharkCommand));
        menu.Items.Add(WorkspaceMenuItem.Entry(DesktopText.Get("Quit"), "close", model.QuitCommand));
        return menu;
    }
}
