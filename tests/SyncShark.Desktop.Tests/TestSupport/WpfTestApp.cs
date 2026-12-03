using System.Windows.Threading;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Runs real compiled WPF resources on their owning STA without starting a production host or tray.</summary>
internal static class WpfTestApp
{
    private static readonly Lazy<App> Instance = new(Start);
    internal static void Run(Action<App> test)
    {
        var app = Instance.Value;
        app.Dispatcher.Invoke(() => test(app));
    }

    private static App Start()
    {
        var ready = new TaskCompletionSource<App>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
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
                Dispatcher.Run();
            }
            catch (Exception error) { ready.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }
}
