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
    private const int MaxTooltipLength = 63;
    private readonly TrayViewModel _viewModel;
    private readonly TrayIconFactory _icons = new();
    private readonly ThemeService _themes;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private TrayFlyoutWindow? _flyout;
    private bool _disposed;

    /// <summary>Creates the tray for one view model.</summary>
    public TrayController(TrayViewModel viewModel, ThemeService themes)
    {
        _viewModel = viewModel;
        _themes = themes;
        _themes.AppearanceChanged += OnAppearanceChanged;
        _menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        _notifyIcon = new Forms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _notifyIcon.MouseClick += OnMouseClick;
        _menu.Opening += OnMenuOpening;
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
        _menu.Opening -= OnMenuOpening;
        _notifyIcon.MouseClick -= OnMouseClick;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icons.Dispose();
        _flyout?.Close();
        _flyout = null;
    }

    private void OnMouseClick(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left)
        {
            return;
        }

        if (_flyout is { IsVisible: true })
        {
            _flyout.Hide();
            return;
        }

        _flyout ??= new TrayFlyoutWindow { DataContext = _viewModel };
        _flyout.ShowNearCursor();
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        RebuildMenu();
        e.Cancel = _menu.Items.Count == 0;
    }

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

    private void RebuildMenu()
    {
        _menu.Items.Clear();

        var stateLine = new Forms.ToolStripMenuItem(_viewModel.MenuStateLine) { Enabled = false };
        _menu.Items.Add(stateLine);
        _menu.Items.Add(new Forms.ToolStripSeparator());

        foreach (var pair in _viewModel.Pairs)
        {
            var root = new Forms.ToolStripMenuItem(pair.MenuLabel);
            root.DropDownItems.Add(new Forms.ToolStripMenuItem(pair.LastRepairLine) { Enabled = false });
            root.DropDownItems.Add(new Forms.ToolStripMenuItem(pair.WaitingText) { Enabled = false });
            root.DropDownItems.Add(new Forms.ToolStripMenuItem(pair.NoticeText) { Enabled = false });
            var syncNow = new Forms.ToolStripMenuItem(DesktopText.Get("RunKindRepair")) { Enabled = _viewModel.CanAct };
            syncNow.ToolTipText = _viewModel.CanAct ? null : _viewModel.DisabledReason;
            syncNow.Click += (_, _) => _viewModel.SyncNowPair.Execute(pair);
            root.DropDownItems.Add(syncNow);
            _menu.Items.Add(root);
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var pause = new Forms.ToolStripMenuItem(_viewModel.PauseResumeText)
        {
            Enabled = _viewModel.CanAct,
            ToolTipText = _viewModel.CanAct ? null : _viewModel.DisabledReason,
        };
        pause.Click += (_, _) => _viewModel.PauseResumeCommand.Execute(null);
        _menu.Items.Add(pause);

        var syncAll = new Forms.ToolStripMenuItem(DesktopText.Get("SyncAllNow"))
        {
            Enabled = _viewModel.SyncAllCommand.CanExecute(null),
            ToolTipText = _viewModel.CanAct ? null : _viewModel.DisabledReason,
        };
        syncAll.Click += (_, _) => _viewModel.SyncAllCommand.Execute(null);
        _menu.Items.Add(syncAll);

        var open = new Forms.ToolStripMenuItem(DesktopText.Get("OpenSyncShark"));
        open.Click += (_, _) => _viewModel.OpenSyncSharkCommand.Execute(null);
        _menu.Items.Add(open);

        var quit = new Forms.ToolStripMenuItem(DesktopText.Get("Quit"));
        quit.Click += (_, _) => _viewModel.QuitCommand.Execute(null);
        _menu.Items.Add(quit);
    }
}
