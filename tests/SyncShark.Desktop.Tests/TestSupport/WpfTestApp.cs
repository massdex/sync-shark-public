using System.Windows.Threading;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Runs real compiled WPF resources on their owning STA without starting a production host or tray.</summary>
public sealed class WpfTestApp : IDisposable
{
    private readonly App application;

    public WpfTestApp()
    {
        var ready = new TaskCompletionSource<App>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                OffscreenWindows.Install();
                var dispatcher = Dispatcher.CurrentDispatcher;
                var posted = new List<DispatcherOperation>();
                void OnPost(object sender, DispatcherHookEventArgs e)
                {
                    if (e.Operation.Priority == DispatcherPriority.Send) posted.Add(e.Operation);
                }
                dispatcher.Hooks.OperationPosted += OnPost;
                App app;
                try { app = new App { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown }; }
                finally { dispatcher.Hooks.OperationPosted -= OnPost; }
                Assert.True(Assert.Single(posted).Abort());
                app.InitializeComponent();
                ready.SetResult(app);
                app.Run();
            }
            catch (Exception error) { ready.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        application = ready.Task.GetAwaiter().GetResult();
    }

    internal void Run(Action<App> test) => application.Dispatcher.Invoke(() => test(application));

    public void Dispose()
    {
        var dispatcher = application.Dispatcher;
        dispatcher.Invoke(() => application.Shutdown());
        dispatcher.Thread.Join();
        // The run's proof that no window or popup reached a monitor.
        System.IO.File.WriteAllLines(System.IO.Path.Combine(AppContext.BaseDirectory, "offscreen-windows.log"),
            OffscreenWindows.Shown.Select(rect => $"{rect} onScreen={OffscreenWindows.OnAnyScreen(rect)}"));
    }
}
