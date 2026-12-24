using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>R07: one effective connection state gates every surface, including after a prior success.</summary>
public sealed class ShellConnectionGateTests
{
    /// <summary>A known folder pauses behind the overlay and resumes from its cursor, not from the root.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Files_keeps_selection_and_stops_the_reader_on_setup_or_failed_status(bool throws)
    {
        var proxy = new TestHostProxy(TestHost.CreateHost());
        var source = new FilesReadTests.Source();
        using var shell = new ShellViewModel(proxy, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), source);
        await shell.LoadAsync();
        var entry = shell.Navigation.Single(n => n.ViewModel is FilesViewModel);
        var files = (FilesViewModel)entry.ViewModel;
        shell.WindowShown(true);
        shell.SelectedNavigation = entry;
        var folder = new Location("account", "Folder");
        await files.Go.ExecuteAsync(folder);
        var pending = source.Reads.Last();
        var cursor = Assert.IsType<FolderChanges>(pending.Input).Cursor;
        proxy.StatusHook = _ => throws ? throw new InvalidOperationException("no reply") : Task.FromResult(StatusRead.Installing);
        await shell.RefreshAsync();
        Assert.True(pending.Token.IsCancellationRequested);
        Assert.Same(entry, shell.SelectedNavigation);
        Assert.Contains(entry, shell.Navigation);
        shell.WindowShown(false);
        shell.WindowShown(true);
        Assert.Same(pending.Input, source.Reads.Last().Input);
        proxy.StatusHook = null;
        await shell.RefreshAsync();
        Assert.Same(files, shell.CurrentViewModel);
        Assert.Equal(folder, files.Current);
        Assert.False(source.Reads.Last().Token.IsCancellationRequested);
        Assert.Equal(cursor, Assert.IsType<FolderChanges>(source.Reads.Last().Input).Cursor);
        Assert.Single(source.Reads, read => read.Input is FolderChildren);
    }

    /// <summary>Unknown capability does not add Files. Only a definitive lack of support removes it.</summary>
    [Fact]
    public async Task A_drop_blocks_programmatic_Files_navigation_until_a_capable_host_returns()
    {
        var proxy = new TestHostProxy(TestHost.CreateHost());
        var ready = await proxy.Inner.GetStatusAsync(default);
        proxy.StatusHook = _ => Task.FromResult(new StatusRead(new(ApiResult.Unavailable), null, []));
        using var shell = Create(proxy);
        await shell.LoadAsync();
        Assert.DoesNotContain(shell.Navigation, n => n.ViewModel is FilesViewModel);
        proxy.StatusHook = null;
        await shell.RefreshAsync();
        var files = shell.Navigation.Single(n => n.ViewModel is FilesViewModel);
        var home = shell.SelectedNavigation;
        proxy.StatusHook = _ => Task.FromResult(new StatusRead(new(ApiResult.NotRunning), null, []));
        await shell.RefreshAsync();
        shell.SelectedNavigation = files;
        Assert.Same(home, shell.SelectedNavigation);
        Assert.Contains(files, shell.Navigation);
        proxy.StatusHook = null;
        await shell.RefreshAsync();
        shell.SelectedNavigation = files;
        Assert.Same(files, shell.SelectedNavigation);
        proxy.StatusHook = _ => Task.FromResult(ready with { Host = ready.Host! with { Methods = [] } });
        await shell.RefreshAsync();
        Assert.DoesNotContain(files, shell.Navigation);
        Assert.Same(home, shell.SelectedNavigation);
        shell.SelectedNavigation = files;
        Assert.Same(home, shell.SelectedNavigation);
        Assert.False(files.IsEnabled);
        proxy.StatusHook = null;
        await shell.RefreshAsync();
        Assert.False(shell.IsConnecting);
        Assert.Contains(files, shell.Navigation);
        Assert.True(files.IsEnabled);

        // Incompatibility removes the retained entry even when the drop already disabled it.
        proxy.StatusHook = _ => Task.FromResult(new StatusRead(new(ApiResult.NotRunning), null, []));
        await shell.RefreshAsync();
        Assert.False(files.IsEnabled);
        var changes = 0;
        shell.PropertyChanged += (_,e) => { if (e.PropertyName == nameof(shell.IsInteractionEnabled)) changes++; };
        proxy.StatusHook = _ => Task.FromResult(new StatusRead(new(ApiResult.Unsupported), null, []));
        await shell.RefreshAsync();
        Assert.DoesNotContain(files, shell.Navigation);
        Assert.Equal(1, changes);
        await shell.RefreshAsync();
        Assert.Equal(1, changes);
    }

    /// <summary>A host that starts or stops offers no Start; the next status read that finds it ready opens the window.</summary>
    [Theory]
    [InlineData("starting")]
    [InlineData("stopping")]
    public async Task A_transient_host_opens_the_window_once_it_is_ready(string state)
    {
        var proxy = new TestHostProxy(TestHost.CreateHost());
        proxy.StatusHook = _ => Task.FromResult<StatusRead>(new(new("ok"), new("fixture", ApiWire.Version, [], state, null, 0), []));
        using var shell = Create(proxy);
        await shell.LoadAsync();
        Assert.False(shell.IsInteractionEnabled);
        Assert.True(shell.ShowConnectionPanel);
        Assert.False(shell.ShowStartButton);
        proxy.StatusHook = null;
        await shell.RefreshAsync();
        Assert.False(shell.ShowConnectionPanel);
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task A_startup_refusal_after_a_successful_read_disables_every_surface()
    {
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host);
        var shell = Create(proxy);
        await shell.LoadAsync();
        var reads = proxy.RecentRunsCalls;
        host.SetReachability(HostReachability.Ok,
            "The host refused startup: the state file is damaged.", true);

        await shell.LoadAsync();

        Assert.True(shell.HasBanner);
        Assert.False(shell.Runs.CanAct);
        Assert.False(shell.Tray.CanAct);
        Assert.False(shell.IsInteractionEnabled);
        Assert.Equal(TrayState.Refused, shell.Tray.State);
        Assert.Empty(shell.Runs.PairOptions);
        Assert.Empty(shell.Tray.Pairs);
        Assert.Equal(reads, proxy.RecentRunsCalls);
    }

    [Fact]
    public async Task An_incompatible_host_after_success_disables_every_surface()
    {
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host);
        var shell = Create(proxy);
        await shell.LoadAsync();
        var reads = proxy.RecentRunsCalls;
        host.SetCompatibility(HostCompatibility.Incompatible, "Version mismatch.");

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.False(shell.Runs.CanAct);
        Assert.False(shell.Tray.CanAct);
        Assert.False(shell.IsInteractionEnabled);
        Assert.Equal(TrayState.Unreachable, shell.Tray.State);
        Assert.Empty(shell.Runs.PairOptions);
        Assert.Empty(shell.Tray.Pairs);
        Assert.Equal(reads, proxy.RecentRunsCalls);
    }

    [Fact]
    public async Task A_thrown_first_status_read_clears_the_tray_and_screens()
    {
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host)
        {
            StatusHook = _ => throw new InvalidOperationException("boom"),
        };
        var shell = new ShellViewModel(proxy, new SynchronousDispatcher(),
            new RecordingDialogService(), new RecordingExternalActions(), ReleasedCommandHost.Sample());

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal(TrayState.Unreachable, shell.Tray.State);
        Assert.False(shell.Tray.CanAct);
        Assert.Empty(shell.Tray.Pairs);
        Assert.Empty(shell.Runs.Runs);
        Assert.False(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task A_thrown_status_after_success_clears_the_banner_version_and_rows()
    {
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host);
        var shell = Create(proxy);
        host.SetReachability(HostReachability.Ok, "A startup warning.", false);
        await shell.LoadAsync();
        Assert.True(shell.HasBanner);
        var reads = proxy.RecentRunsCalls;
        proxy.StatusHook = _ => throw new InvalidOperationException("after success");

        await shell.LoadAsync();

        Assert.False(shell.HasBanner);
        Assert.Empty(shell.Tray.Pairs);
        Assert.Empty(shell.Runs.Runs);
        Assert.Equal(reads, proxy.RecentRunsCalls);
        Assert.Equal("after success", shell.ConnectionDetail);

        proxy.StatusHook = null;
        await shell.RefreshAsync();
        Assert.False(shell.ShowConnectionPanel);
        Assert.Null(shell.ErrorMessage);
    }

    [Fact]
    public async Task A_fresh_trust_refusal_outranks_an_earlier_uncertain_start()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);
        var proxy = new TestHostProxy(host)
        {
            StartHook = _ =>
            {
                host.SetReachability(HostReachability.NotTrusted);
                return Task.FromResult(new HostStartResult(HostStartStatus.Uncertain,
                    "The start may have taken effect."));
            },
        };
        var shell = Create(proxy);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.Equal(ClientText.Get(ClientKey.HostNotTrustedHeading), shell.ConnectionTitle);
        Assert.NotEqual(ClientText.Get(ClientKey.StartUncertainTitle), shell.ConnectionTitle);
        Assert.False(shell.ShowStartButton);
    }

    [Fact]
    public async Task A_fresh_startup_refusal_outranks_an_earlier_uncertain_start()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);
        var proxy = new TestHostProxy(host)
        {
            StartHook = _ =>
            {
                host.SetReachability(HostReachability.Ok, "The host refused startup: state damaged.", true);
                return Task.FromResult(new HostStartResult(HostStartStatus.Uncertain,
                    "The start may have taken effect."));
            },
        };
        var shell = Create(proxy);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.True(shell.HasBanner);
        Assert.Contains("state damaged", shell.BannerText);
        Assert.False(shell.ShowConnectionPanel);
    }

    [Fact]
    public async Task A_fresh_incompatibility_outranks_an_earlier_uncertain_start()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);
        var proxy = new TestHostProxy(host)
        {
            StartHook = _ =>
            {
                host.SetReachability(HostReachability.Ok);
                host.SetCompatibility(HostCompatibility.Incompatible, "Version mismatch after start.");
                return Task.FromResult(new HostStartResult(HostStartStatus.Uncertain,
                    "The start may have taken effect."));
            },
        };
        var shell = Create(proxy);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal(ClientText.Get(ClientKey.HostIncompatibleHeading), shell.ConnectionTitle);
        Assert.Contains("Version mismatch", shell.ConnectionDetail);
    }

    [Fact]
    public async Task A_start_uncertain_answer_survives_the_immediate_status_reread()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);
        var starts = 0;
        var proxy = new TestHostProxy(host)
        {
            StartHook = _ =>
            {
                if (++starts == 1)
                    return Task.FromResult(new HostStartResult(HostStartStatus.Uncertain, "The start may have taken effect."));
                host.SetReachability(HostReachability.Ok);
                return Task.FromResult(new HostStartResult(HostStartStatus.Ready, null));
            },
        };
        var shell = Create(proxy);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal(ClientText.Get(ClientKey.StartUncertainTitle), shell.ConnectionTitle);
        Assert.Contains("may have taken effect", shell.ConnectionDetail);
        Assert.True(shell.ShowStartButton);
        Assert.True(shell.StartHostCommand.CanExecute(null));
        Assert.Equal(1, starts);

        await shell.StartHostCommand.ExecuteAsync();

        Assert.Equal(2, starts);
        Assert.False(shell.ShowConnectionPanel);
        Assert.True(shell.IsInteractionEnabled);
    }

    /// <summary>A host that was still starting when its start stayed unclear opens the window at a later status read, without another start.</summary>
    [Fact]
    public async Task An_unclear_start_that_answers_later_connects_without_another_start()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);
        var starts = 0;
        var proxy = new TestHostProxy(host);
        proxy.StartHook = _ =>
        {
            starts++;
            host.SetReachability(HostReachability.Ok);
            proxy.StatusHook = _ => Task.FromResult<StatusRead>(new(new("ok"), new("fixture", ApiWire.Version, [], "starting", null, 0), []));
            return Task.FromResult(new HostStartResult(HostStartStatus.Uncertain, null));
        };
        var shell = Create(proxy);
        await shell.LoadAsync();
        await shell.StartHostCommand.ExecuteAsync();
        Assert.Equal(ClientText.Get(ClientKey.StartUncertainDetail), shell.ConnectionDetail);

        proxy.StatusHook = null;
        await shell.RefreshAsync();

        Assert.Equal(1, starts);
        Assert.False(shell.ShowConnectionPanel);
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task A_failed_start_answer_survives_the_immediate_status_reread()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);
        var proxy = new TestHostProxy(host)
        {
            StartHook = _ => Task.FromResult(new HostStartResult(HostStartStatus.Failed,
                "The host start failed with a specific reason.")),
        };
        var shell = Create(proxy);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.Equal(ClientText.Get(ClientKey.HostUnavailableHeading), shell.ConnectionTitle);
        Assert.Contains("specific reason", shell.ConnectionDetail);
    }

    private static ShellViewModel Create(TestHostProxy host)
    {
        return new ShellViewModel(host, new SynchronousDispatcher(),
            new RecordingDialogService(), new RecordingExternalActions(), ((FakeHostClient)host.Inner).Commands);
    }
}
