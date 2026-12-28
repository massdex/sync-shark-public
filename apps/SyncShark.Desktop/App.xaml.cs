using System.Windows;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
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

    // One start sequence whose order matters: the log opens before anything can fail, a second launch hands over and leaves before it creates
    // a window or tray, the theme applies before the first window, and requests are served only after the first status read.
    /// <inheritdoc />
    protected override async void OnStartup(StartupEventArgs e)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var settings = SettingsParser.Load();
        global::SyncShark.Cli.Shared.LogFiles.OpenApp(localAppData,settings.LogBufferCharacters);
        base.OnStartup(e);
        try
        {
            var initial = ExplorerRequest.Parse(e.Args);
            _singleInstance = new SingleInstance(initial, Accept, settings: settings);
            if (!_singleInstance.IsFirstInstance)
            {
                await _singleInstance.Forward(initial);
                Shutdown();
                return;
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(global::SyncShark.Cli.Shared.LogFiles.Report(nameof(App), exception), ClientText.Get(ClientKey.AppTitle), MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _themeService = new ThemeService(this);
        _themeService.Start(localAppData);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var dispatcher = new WpfUiDispatcher();
        var dialogs = new WpfDialogService();
        _mainWindow = new MainWindow();
        _shell = CreateLiveShell(_mainWindow, dispatcher, dialogs, settings, StartedWithHost(e.Args, WindowsStartup.RunKey));
        _mainWindow.DataContext = _shell;
        _shell.ShowWindowRequested += ShowMainWindow;
        _shell.QuitRequested += Quit;
        MainWindow = _mainWindow;
        _trayController = new TrayController(_shell.Tray, _themeService);
        if (!InTray(e.Args)) _mainWindow.Show();
        await _shell.LoadAsync();
        _ = Task.Run(global::SyncShark.Cli.Shared.ReleaseUpdates.Default.ClearLeftovers); // In the background: it hashes the old setup.
        await ServeRequestsAsync();
    }

    private static bool InTray(string[] args) => args.Contains(DesktopLaunch.TrayArgument, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether Windows starts this app and the host at the same sign-in, so that the host may answer only after the first look.</summary>
    internal static bool StartedWithHost(string[] args, string runKey) => InTray(args) && WindowsStartup.Sync.IsOn(runKey);

    private void Accept(ExplorerRequest? request)
    {
        if (!requests.Writer.TryWrite(request)) throw new IOException(ClientText.Get(ClientKey.InstanceUnavailable));
    }

    private async Task ServeRequestsAsync()
    {
        await foreach (var request in requests.Reader.ReadAllAsync())
        {
            if (_shell == null) break;
            try
            {
                if (request == null) ShowMainWindow();
                else await ExplorerMenu.Dispatch(request,_shell);
            }
            catch (Exception error)
            {
                ShowMainWindow();
                MessageBox.Show(global::SyncShark.Cli.Shared.LogFiles.Report(nameof(App),error),request?.Label ?? ClientText.Get(ClientKey.AppTitle),MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }
    }

    private ShellViewModel CreateLiveShell(MainWindow window, IUiDispatcher dispatcher, IDialogService dialogs, EngineSettings settings, bool startedWithHost)
    {
        // A file for each start, like every other log: a full one never keeps out what a later start has to say.
        var details = global::SyncShark.Cli.Shared.LogFiles.NewAppLog(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var live = new LiveHost(writeDiagnostic:(text,limits,ct)=>DiagnosticFile.Append(details,text,limits,ct),loaded:settings,startedWithHost:startedWithHost);
        var shell = new ShellViewModel(live, dispatcher, dialogs, new WpfExternalActions(), live, _themeService, settings: settings);
        window.ContentRendered += FirstRender;
        return shell;

        void FirstRender(object? sender, EventArgs args)
        {
            ((Window)sender!).ContentRendered -= FirstRender;
            Activated += CheckOnForeground;
            CheckOnForeground(sender, args);
        }
        void CheckOnForeground(object? sender, EventArgs args) => _shell?.Settings?.CheckForUpdates.Execute(args);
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
        global::SyncShark.Cli.Shared.LogFiles.App?.Dispose();
    }
}
