namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class XamlSmokeTests
{
    /// <summary>Checks the full window in each theme during startup, account loading, refusal, host absence and update.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Shell_connection_and_loading_states_render_as_full_windows(string theme) => wpf.Run(app => {
        var prior=app.Resources.MergedDictionaries[0];
        var host=TestHost.CreateHost(); var reader=new TestHostProxy(host); using var themes=RenderThemes(app);
        var cold=new TaskCompletionSource<StatusRead>(); reader.StatusHook=_=>cold.Task;
        using var shell=new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands,themes);
        var window=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
        var accounts=new TaskCompletionSource();
        try {
            app.Resources.MergedDictionaries[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            var load=shell.LoadAsync(); window.Show(); window.UpdateLayout();
            Assert.True(shell.IsConnecting); Capture((FrameworkElement)window.Content,$"HomeConnecting-{theme}");
            reader.StatusHook=null; cold.SetResult(TestHost.ReadStatusAsync(host).GetAwaiter().GetResult());
            Settle(()=>load.IsCompleted); Assert.True(shell.IsInteractionEnabled); Capture((FrameworkElement)window.Content,$"HomeReady-{theme}");
            host.Commands.HoldReplies=accounts.Task;
            shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Accounts);
            Settle(()=>shell.CurrentViewModel==shell.Accounts); Assert.True(shell.Accounts.Reading);
            Capture((FrameworkElement)window.Content,$"ConnectionsLoading-{theme}");
            accounts.SetResult(); host.Commands.HoldReplies=null; Settle(()=>!shell.Accounts.Reading);
            host.SetReachability(HostReachability.Ok,"The host is unavailable.",startupRefused:true); Refresh();
            Assert.True(shell.HasBanner); Assert.False(shell.IsInteractionEnabled); Capture((FrameworkElement)window.Content,$"WorkspaceRefused-{theme}");
            host.SetReachability(HostReachability.NotRunning); Refresh();
            Assert.True(shell.ShowConnectionPanel && shell.ShowStartButton); Capture((FrameworkElement)window.Content,$"ConnectionNotRunning-{theme}");
            reader.StatusHook=_=>Task.FromResult(StatusRead.Installing); Refresh();
            Assert.True(shell.ShowConnectionPanel && shell.Tray.IsUpdating); Capture((FrameworkElement)window.Content,$"ConnectionUpdating-{theme}");
            void Refresh() { var read=shell.RefreshAsync(); Settle(()=>read.IsCompleted); }
            void Settle(Func<bool> done) { Assert.True(SpinWait.SpinUntil(()=>{window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);return done();},TimeSpan.FromSeconds(5))); window.UpdateLayout(); }
        } finally {accounts.TrySetResult();window.Hide();window.DataContext=null;window.Close();app.Resources.MergedDictionaries[0]=prior;}
    });
}
