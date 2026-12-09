using System.Windows;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.Views.Shell;

namespace Massdex.SyncShark.Desktop;

/// <summary>The application: one instance, one host adapter, the theme, the window and the tray.</summary>
public partial class App : Application
{
    private SingleInstance? _singleInstance;
    private ThemeService? _themeService;
    private TrayController? _trayController;
    private ShellViewModel? _shell;
    // SingleInstance serves launches concurrently and acknowledges each after enqueueing; its open-request shortcut states why this is unbounded.
    private readonly System.Threading.Channels.Channel<ExplorerRequest?> requests = System.Threading.Channels.Channel.CreateUnbounded<ExplorerRequest?>();
    private MainWindow? _mainWindow;
    private bool _isQuitting;

    /// <summary>Whether Quit started; the window may then close instead of hiding.</summary>
    public bool IsQuitting => _isQuitting;

    /// <inheritdoc />
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var initial = ExplorerRequest.Parse(e.Args);
            _singleInstance = new SingleInstance(initial,request => { if (!requests.Writer.TryWrite(request)) throw new IOException(DesktopText.Get("InstanceUnavailable")); });
            if (!_singleInstance.IsFirstInstance) { await _singleInstance.Forward(initial); Shutdown(); return; }
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, DesktopText.Get("AppTitle"), MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _themeService = new ThemeService(this);
        _themeService.Start();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var dispatcher = new WpfUiDispatcher();
        var dialogs = new WpfDialogService();
        if (e.Args.Any(a => a.StartsWith(FakeHostScenarios.ArgumentPrefix, StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--scenario", StringComparison.OrdinalIgnoreCase)))
        {
            var fixture = new FakeHostClient(FakeHostScenarios.FromCommandLine(e.Args), simulateLive: true);
            _shell = new ShellViewModel(fixture, dispatcher, dialogs, new WpfExternalActions(), fixture, _themeService, fixture:true);
        }
        else
        {
            var live = new LiveHost { FixWindowsNames = () => _themeService.FixWindowsNames };
            _shell = new ShellViewModel(live, dispatcher, dialogs, new WpfExternalActions(), live, _themeService);
        }
        _mainWindow = new MainWindow { DataContext = _shell };
        _shell.ShowWindowRequested += ShowMainWindow;
        _shell.QuitRequested += Quit;
        MainWindow = _mainWindow;
        _trayController = new TrayController(_shell.Tray, _themeService);
        if (!e.Args.Contains(WpfExternalActions.TrayArgument, StringComparer.OrdinalIgnoreCase)) _mainWindow.Show();
        await _shell.LoadAsync();
        await foreach (var request in requests.Reader.ReadAllAsync())
        {
            if (_shell == null) break;
            try { if (request == null) ShowMainWindow(); else await ExplorerMenu.Dispatch(request,_shell); }
            catch (Exception error) { ShowMainWindow(); MessageBox.Show(error.Message,request?.Label ?? DesktopText.Get("AppTitle"),MessageBoxButton.OK,MessageBoxImage.Error); }
        }
    }

    /// <summary>Shows and focuses the window, restoring it if minimized.</summary>
    public void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    /// <summary>Ends the Desktop; the host keeps syncing.</summary>
    public void Quit()
    {
        if (_isQuitting)
        {
            return;
        }

        _isQuitting = true;
        DisposeWorkspace();
        _mainWindow?.Close();
        _mainWindow = null;
        _singleInstance?.Dispose();
        _singleInstance = null;
        Shutdown();
    }

    private void DisposeWorkspace()
    {
        requests.Writer.TryComplete();
        _trayController?.Dispose();
        _trayController = null;
        _shell?.Dispose();
        _shell = null;
        _themeService?.Dispose();
        _themeService = null;
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        if (!_isQuitting)
        {
            DisposeWorkspace();
            _singleInstance?.Dispose();
        }

        base.OnExit(e);
    }
}
