using System.Windows;
using SyncShark.Core.Contracts;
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
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        global::SyncShark.Cli.Shared.LogFiles.OpenApp(localAppData,SettingsParser.Load().LogBufferCharacters);
        base.OnStartup(e);
        try
        {
            var initial = ExplorerRequest.Parse(e.Args);
            _singleInstance = new SingleInstance(initial,request => { if (!requests.Writer.TryWrite(request)) throw new IOException(ClientText.Get(ClientKey.InstanceUnavailable)); });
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
        _themeService.Start(localAppData);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var dispatcher = new WpfUiDispatcher();
        var dialogs = new WpfDialogService();
        _mainWindow = new MainWindow();
        if (FakeHostScenarios.FromCommandLine(e.Args) is {} scenario)
        {
            var fixture = new FakeHostClient(scenario, simulateLive: true);
            _shell = new ShellViewModel(fixture, dispatcher, dialogs, new WpfExternalActions(), fixture, _themeService, fixture:true);
        }
        else
        {
            _shell = CreateLiveShell(_mainWindow, dispatcher, dialogs);
        }
        _mainWindow.DataContext = _shell;
        _shell.ShowWindowRequested += ShowMainWindow;
        _shell.QuitRequested += Quit;
        MainWindow = _mainWindow;
        _trayController = new TrayController(_shell.Tray, _themeService);
        if (!e.Args.Contains(DesktopLaunch.TrayArgument, StringComparer.OrdinalIgnoreCase)) _mainWindow.Show();
        await _shell.LoadAsync();
        await ServeRequestsAsync();
    }

    private async Task ServeRequestsAsync()
    {
        await foreach (var request in requests.Reader.ReadAllAsync())
        {
            if (_shell == null) break;
            try { if (request == null) ShowMainWindow(); else await ExplorerMenu.Dispatch(request,_shell); }
            catch (Exception error) { ShowMainWindow(); MessageBox.Show(error.Message,request?.Label ?? DesktopText.Get("AppTitle"),MessageBoxButton.OK,MessageBoxImage.Error); }
        }
    }

    private ShellViewModel CreateLiveShell(MainWindow window, IUiDispatcher dispatcher, IDialogService dialogs)
    {
        var live = new LiveHost(writeDiagnostic:WriteLocalDiagnostic);
        var shell = new ShellViewModel(live, dispatcher, dialogs, new WpfExternalActions(), live, _themeService);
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

    private string? diagnosticPath;
    private Task WriteLocalDiagnostic(string text,EngineSettings settings,CancellationToken ct)
    {
        diagnosticPath ??= Path.Combine(System.Windows.Forms.Application.LocalUserAppDataPath,
            ResourceNames.LogFileName(Path.GetFileNameWithoutExtension(System.Windows.Forms.Application.ExecutablePath)));
        return WriteDiagnostic(diagnosticPath,text,settings,ct);
    }

    internal static async Task WriteDiagnostic(string path,string text,EngineSettings settings,CancellationToken ct)
    {
        var bytes=System.Text.Encoding.UTF8.GetBytes(text+Environment.NewLine);
        await using var file=new FileStream(path,new FileStreamOptions {Mode=FileMode.Append,Access=FileAccess.Write,Share=FileShare.Read,Options=FileOptions.Asynchronous});
        if(file.Length+bytes.Length<=settings.DiagnosticLogMaxBytes && new DriveInfo(path).AvailableFreeSpace-bytes.Length>=settings.DiagnosticDiskReserveBytes)
            await file.WriteAsync(bytes,ct);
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
