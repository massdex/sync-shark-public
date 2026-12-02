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
    private IWorkspace? _shell;
    private MainWindow? _mainWindow;
    private bool _isQuitting;

    /// <summary>Whether Quit started; the window may then close instead of hiding.</summary>
    public bool IsQuitting => _isQuitting;

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _singleInstance = new SingleInstance();
        }
        catch (InvalidOperationException exception)
        {
            MessageBox.Show(exception.Message, DesktopText.Get("AppTitle"), MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.Dispose();
            Shutdown();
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
            _shell = new ShellViewModel(fixture, dispatcher, dialogs, new WpfExternalActions(), fixture.Commands, _themeService);
        }
        else
        {
            var path = e.Args is ["--cli-path", var injected] ? Path.GetFullPath(injected) : CliTransport.InstalledPath;
            var live = new LiveHost(new CliTransport(path, DesktopText.Get("CliNotInstalled")));
            _shell = new LiveWorkspace(live, dialogs, dispatcher, _themeService);
        }
        _mainWindow = new MainWindow { DataContext = _shell };
        _shell.ShowWindowRequested += ShowMainWindow;
        _shell.QuitRequested += Quit;
        _singleInstance.ActivationRequested += () => Dispatcher.Invoke(ShowMainWindow);
        _singleInstance.Listen();
        MainWindow = _mainWindow;
        _trayController = new TrayController(_shell.Tray);
        _mainWindow.Show();
        _ = _shell.LoadAsync();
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
