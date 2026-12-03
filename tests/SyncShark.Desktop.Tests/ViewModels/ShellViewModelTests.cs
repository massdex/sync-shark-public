using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The shell: first read, navigation, reachability, start and the startup banner.</summary>
public sealed class ShellViewModelTests
{
    [Fact]
    public async Task Status_wakes_read_history_only_for_changed_visible_membership()
    {
        var host=TestHost.CreateHost(); var proxy=new TestHostProxy(host);
        using var shell=new ShellViewModel(proxy,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
        await shell.LoadAsync(); await shell.RefreshAsync(); Assert.Equal(0,proxy.RecentRunsCalls);
        shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
        Assert.Equal(1,proxy.RecentRunsCalls);
        var status=await host.GetStatusAsync(CancellationToken.None);
        proxy.StatusHook=_=>Task.FromResult<StatusRead>((status.Reply,status.Host,status.Pairs.Select(p=>p with {Phase="Acting"}).ToArray()));
        await shell.RefreshAsync(); Assert.Equal(1,proxy.RecentRunsCalls);
        proxy.StatusHook=_=>Task.FromResult<StatusRead>((status.Reply,status.Host,status.Pairs.Select(p=>p with {Running=!p.Running}).ToArray()));
        await shell.RefreshAsync(); Assert.Equal(2,proxy.RecentRunsCalls);
        shell.SelectedNavigation=shell.Navigation[0]; proxy.StatusHook=null;
        await shell.RefreshAsync(); Assert.Equal(2,proxy.RecentRunsCalls);
    }

    [Fact]
    public async Task The_first_status_read_fills_both_screens_and_leaves_connecting()
    {
        var (_, shell) = Create();

        await shell.LoadAsync();

        Assert.False(shell.IsConnecting);
        Assert.False(shell.ShowConnectionPanel);
        Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        Assert.Equal(4, shell.PairsPage.Pairs.Count());
        Assert.Equal(5, shell.Navigation.Count);
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task The_sidebar_switches_between_the_two_screens()
    {
        var (_, shell) = Create();
        await shell.LoadAsync();

        shell.SelectedNavigation = shell.Navigation.Single(entry => entry.ViewModel == shell.Runs);

        Assert.IsType<RunsViewModel>(shell.CurrentViewModel);
        Assert.Same(shell.Runs, shell.SelectedNavigation!.ViewModel);
    }

    [Fact]
    public async Task A_confirmed_absent_host_shows_the_start_panel_and_clears_pairs()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.NotRunning);

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal("Sync Shark isn't running", shell.ConnectionTitle);
        Assert.True(shell.ShowStartButton);
        Assert.False(shell.ShowCheckAgainButton);
        Assert.Empty(shell.Runs.PairOptions);
        Assert.False(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task Starting_the_host_returns_the_screens()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.NotRunning);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.False(shell.ShowConnectionPanel);
        Assert.Equal(4, shell.PairsPage.Pairs.Count());
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task A_startup_refusal_is_a_banner_and_the_tray_is_red()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.Ok,
            "The host refused startup: the state file is damaged.", true);

        await shell.LoadAsync();

        Assert.True(shell.HasBanner);
        Assert.Equal("The host refused startup: the state file is damaged.", shell.BannerText);
        Assert.Equal(TrayState.Refused, shell.Tray.State);
    }

    [Fact]
    public async Task An_incompatible_host_shows_the_plain_message_and_no_actions()
    {
        var (host, shell) = Create();
        host.SetCompatibility(HostCompatibility.Incompatible, "Version mismatch.");

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal("Sync Shark can't be used by this Desktop", shell.ConnectionTitle);
        Assert.Equal("Version mismatch.", shell.ConnectionDetail);
        Assert.False(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task Confirmed_absence_sends_nothing_before_the_explicit_start()
    {
        var host = new FakeHostClient(FakeHostScenario.HostNotRunning);
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync(); Assert.Equal(0, host.Commands.Sends); Assert.True(shell.ShowStartButton);
        await shell.StartHostCommand.ExecuteAsync(); Assert.True(host.Commands.Present); Assert.True(shell.IsInteractionEnabled);
        Assert.Equal(0, host.Commands.Sends);
    }

    private static (FakeHostClient Host, ShellViewModel Shell) Create()
    {
        var host = TestHost.CreateHost();
        var shell = new ShellViewModel(host, new SynchronousDispatcher(),
            new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        return (host, shell);
    }
}
