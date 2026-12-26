using System.Windows.Input;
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

    /// <summary>Runs the test under one shipped theme and puts the previous one back.</summary>
    internal void Run(string theme, Action<App> test) => Run(app =>
    {
        var themes = app.Resources.MergedDictionaries;
        var previous = themes[0];
        themes[0] = new System.Windows.ResourceDictionary { Source = new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml", UriKind.Relative) };
        try { test(app); }
        finally { themes[0] = previous; }
    });

    public void Dispose()
    {
        var dispatcher = application.Dispatcher;
        // A closing menu can still hold the mouse; WPF would release it after its pen thread has ended, and wait for ever.
        dispatcher.Invoke(() =>
        {
            Mouse.Capture(null);
            application.Shutdown();
        });
        dispatcher.Thread.Join();
        // No window or popup may have reached a monitor; a failure here fails the run.
        Assert.DoesNotContain(OffscreenWindows.Shown, OffscreenWindows.OnAnyScreen);
    }
}
