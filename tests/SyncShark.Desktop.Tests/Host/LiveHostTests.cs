using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>How the Desktop client reports reaching the host pipe: absent, present but busy, or served by an untrusted process.</summary>
public sealed class LiveHostTests
{
    /// <summary>Only definite absence permits start; a local test server is never the signed host.</summary>
    [Theory, InlineData(false, ApiResult.NotRunning), InlineData(true, ApiResult.NotTrusted)]
    public async Task Reaching_the_host_pipe_distinguishes_absent_and_untrusted_hosts(bool served, string status)
    {
        var name = Guid.NewGuid().ToString("N");
        using var server = served ? new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly) : null;
        using var live = new LiveHost(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), name);
        Assert.Equal(status, (await live.Call(HostMethods.HostGet, new Empty())).Status);
    }

    /// <summary>Only the tray start of Windows, beside its own start of sync, expects a host that is not there yet.</summary>
    [Theory, InlineData("--tray", true, true), InlineData("--tray", false, false), InlineData("--explorer", true, false), InlineData(null, true, false)]
    public void Only_the_tray_that_Windows_starts_beside_sync_expects_the_host(string? argument, bool syncEntry, bool expected)
    {
        var runKey = @"Software\" + Guid.NewGuid();
        try
        {
            if (syncEntry) WindowsStartup.Sync.Set(true, runKey);
            Assert.Equal(expected, App.StartedWithHost(argument == null ? [] : [argument], runKey));
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(runKey, throwOnMissingSubKey: false); }
    }

    /// <summary>A tray that asked before the host was there finds it by itself, and shows its pairs.</summary>
    [Fact]
    public async Task A_tray_that_asks_before_the_host_is_there_connects_by_itself()
    {
        using var live = Absent(startedWithHost: true);
        var host = TestHost.CreateHost();
        // No pair is known until the second look brings one.
        var pairs = new StatusPairsHost(host.Commands);
        var looks = 0;
        ShellViewModel? shell = null;
        (bool Panel, bool Start, int Pairs)? first = null;
        var proxy = new TestHostProxy(live) { StatusHook = ct => {
            if (looks++ == 0) return live.GetStatusAsync(ct);
            // What the first look left on the screen, taken as the next one begins: it may begin before the load returns.
            first ??= (shell!.ShowConnectionPanel, shell.StartHostCommand.CanExecute(null), shell.PairsPage.Pairs.Count);
            pairs.Set(TestHost.Pair("late", "Late pair", @"D:\Parent", "/Parent", "account"));
            return host.GetStatusAsync(ct);
        } };
        using var opened = shell = new ShellViewModel(proxy, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), pairs);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(shell.ShowStartButton) && !shell.ShowStartButton) connected.TrySetResult(); };
        await shell.LoadAsync();
        await Task.WhenAny(connected.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Multiple(
            () => Assert.Equal((true, true, 0), first),
            () => Assert.Equal(["late"], shell.PairsPage.Pairs.Select(pair => pair.Facts.Definition.Id)),
            () => Assert.False(shell.StartHostCommand.CanExecute(null)));
    }

    /// <summary>A tray without the start of sync, and an app opened by hand, look once and leave the start to the user.</summary>
    [Fact]
    public async Task An_app_that_expects_no_host_does_not_look_again()
    {
        using var alone = Absent(startedWithHost: false);
        using var expecting = Absent(startedWithHost: true);
        var again = 0;
        alone.HostChanged += (_, _) => again++;
        var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        expecting.HostChanged += (_, _) => wake.TrySetResult();
        Assert.Equal(ApiResult.NotRunning, (await alone.GetStatusAsync(default)).Reply.Status);
        // The other one asked later with the same wait: when it looks again, this one would have done so too.
        Assert.Equal(ApiResult.NotRunning, (await expecting.GetStatusAsync(default)).Reply.Status);
        await wake.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, again);
    }

    /// <summary>While the host does not come, every look offers Start, and the tray itself starts nothing.</summary>
    [Fact]
    public async Task A_host_that_never_comes_leaves_Start_to_the_user()
    {
        using var live = Absent(startedWithHost: true);
        int looks = 0, starts = 0;
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proxy = new TestHostProxy(live) {
            StatusHook = ct => { if (++looks == 3) third.TrySetResult(); return live.GetStatusAsync(ct); },
            StartHook = _ => { starts++; return Task.FromResult(new HostStartResult(HostStartStatus.Ready, null)); } };
        using var shell = new ShellViewModel(proxy, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), TestHost.CreateHost().Commands);
        await shell.LoadAsync();
        await third.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ClientText.Get(ClientKey.HostNotRunningHeading), shell.ConnectionTitle);
        Assert.True(shell.StartHostCommand.CanExecute(null)); Assert.Equal(0, starts);
    }

    // A session on a pipe that nobody serves; it looks again after a short wait where it does so at all.
    private static LiveHost Absent(bool startedWithHost)
    {
        var name = Guid.NewGuid().ToString("N");
        var settings = SettingsParser.Load();
        return new(Path.Combine(Path.GetTempPath(), name), name, loaded: settings with { Backoff = settings.Backoff with { InitialBackoffSeconds = 0.05 } }, startedWithHost: startedWithHost);
    }

    /// <summary>A busy open stays pending through a full probe and still authenticates the next listener.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Busy_pipe_waits_for_checked_open_or_cancellation(bool cancel)
    {
        var name = Guid.NewGuid().ToString("N");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var other = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        await Task.WhenAll(server.WaitForConnectionAsync(limit.Token), other.ConnectAsync(limit.Token));
        using var live = new LiveHost(Path.Combine(Path.GetTempPath(), name), name);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var pending = live.Call(HostMethods.HostGet, new Empty(), stop.Token);
        using var probe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        var timeout = SettingsParser.Load().HostPipeConnectTimeoutMilliseconds;
        await Assert.ThrowsAsync<TimeoutException>(() => PeerIdentity.ConnectAsync(probe, name, timeout + timeout, limit.Token));
        Assert.False(pending.IsCompleted);
        if (cancel) {
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        } else {
            server.Disconnect();
            await server.WaitForConnectionAsync(limit.Token);
            Assert.Equal(ApiResult.NotTrusted, (await pending).Status);
            Assert.Equal(0, await server.ReadAsync(new byte[1], limit.Token));
        }
    }

    /// <summary>A watch that loses readiness calls the status reader; an unsupported watch does not spin.</summary>
    [Theory, InlineData(ApiResult.NotReady, true), InlineData(ApiResult.Unsupported, false)]
    public async Task Watch_recovers_only_transient_failures(string status, bool recover)
    {
        var fake = TestHost.CreateHost();
        var wire = new StatusPairsHost(fake.Commands) { WatchLog = (_, _) => Task.FromResult(new ApiResult(status)) };
        using var live = new LiveHost();
        int wakes = 0;
        live.HostChanged += (_, _) => wakes++;
        await live.Logs.WatchState(wire, fake, 1, new CancellationTokenSource());
        Assert.Equal(recover ? 1 : 0, wakes);
    }

    /// <summary>An unavailable endpoint refuses reads and previews too, but records only confirmed actions.</summary>
    [Fact]
    public async Task Refusals_log_actions_but_not_reads_or_previews()
    {
        var preview = new ItemRename("pair", [], Preview: true);
        var confirm = preview with { Preview = false };
        Assert.True(ApiWire.IsAction(true, confirm));
        Assert.False(ApiWire.IsAction(false, confirm));
        foreach (var input in new object[] { preview, new EmptyBin(true), new AddPair("pair", "local", "/remote", "account", Preview: true),
            new AcceptRoots("pair", "choice", Preview: true), new SetExclusion("pair", [], Preview: true), new DropboxCall("account", "route", true) })
            Assert.False(ApiWire.IsAction(true, input));

        var root = Directory.CreateTempSubdirectory();
        try {
            using var live = new LiveHost();
            var send = live.BindNoticeAction();
            var rename = HostMethods.For<ItemRename>();
            using (LogFiles.OpenApp(root.FullName)) {
                Assert.Equal(ApiResult.Unavailable, (await live.Call(HostMethods.PairList, new PageFrom())).Status);
                Assert.Equal(ApiResult.Unavailable, (await live.Call(HostMethods.For<DropboxCall>(), new DropboxCall("account", "route", true))).Status);
                Assert.Equal(ApiResult.Unavailable, (await send(rename, preview, default)).Status);
                Assert.Equal(ApiResult.Unavailable, (await send(rename, confirm, default)).Status);
            }
            var file = Assert.Single(Directory.GetFiles(ResourceNames.LogDirectory(root.FullName)));
            Assert.EndsWith("\tIssue\titem.rename\t\t\tunavailable", Assert.Single(File.ReadAllLines(file)));
        } finally { root.Delete(true); }
    }

    /// <summary>Only the original wire call can send; detached batch and row retries must report unavailability.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData(ApiResult.Stale, null)]
    [InlineData(ApiResult.Unknown, null)]
    [InlineData(ApiResult.Unknown, TextKey.RequestFailed)]
    public async Task Notice_wire_keeps_the_original_instance_and_never_replays(string? status, TextKey? refusal)
    {
        var name = Guid.NewGuid().ToString("N");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = limit.Token;
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(ct), client.ConnectAsync(ct));
        var page = new ItemList("pair", ItemList.Notices, GroupBy: ItemList.ByReason, Group: "reason");
        var pending = ApiExchange.Send(client, HostMethods.ItemRetry, page, "original", ct);
        var frame = await PipeFrame.ReadAsync(server, ct);
        var call = JsonSerializer.Deserialize<ApiCall>(frame.AsSpan(1), ApiWire.Json)!;
        Assert.Equal("original", call.Instance);
        Assert.Equal(page, ApiWire.Input<ItemList>(call.Params));
        if (status == null) server.Disconnect();
        else await PipeFrame.WriteAsync(server, ApiWire.ResultFrame(new(status, Refusal: refusal)), ct);
        var reply = await pending;
        Assert.Equal(status ?? ApiResult.Unknown, reply.Status);
        Assert.Equal(refusal, reply.Refusal);
        Assert.Equal(status != null, client.IsConnected);
        using var live = new LiveHost(Path.Combine(Path.GetTempPath(), name), name);
        var retry = ((IStructuredHost)live).BindNoticeAction();
        Assert.Equal(ApiResult.Unavailable, (await retry(HostMethods.ItemRetry, page, ct)).Status);
        Assert.Equal(ApiResult.Unavailable, (await live.Call(HostMethods.ItemRetry, new ItemPath(page.Pair, "child"), ct)).Status);
        if (status != null) {
            client.Dispose();
            Assert.Equal(0, await server.ReadAsync(new byte[1], ct));
        }
    }

    /// <summary>An unknown catalog operation kind is refused, never silently treated as a read.</summary>
    [Fact]
    public void An_unknown_operation_kind_is_refused() => Assert.Throws<InvalidDataException>(() => CliCatalogResource.ChangesState("bogus"));

    /// <summary>A log is asked for as long as a display reads it; one that ended is not asked for at the next status read.</summary>
    [Fact]
    public async Task Status_reads_ask_only_for_logs_that_can_still_grow()
    {
        var fake = TestHost.CreateHost();
        var asked = new List<string?>();
        var ended = false;
        var wire = new StatusPairsHost(fake.Commands) { WatchLog = (watch, ct) => {
            asked.Add(watch.Log);
            return watch.Log == null ? Task.FromResult(new ApiResult(ApiResult.Unsupported))
                : ended ? Task.FromResult(new ApiResult(ApiResult.Ok, new Wake(1, 0, true) { Closed = true })) : new TaskCompletionSource<ApiResult>().Task.WaitAsync(ct);
        } };
        using var live = new LiveHost();
        Task Watch() => live.Logs.WatchState(wire, fake, 1, new CancellationTokenSource());
        void Read(string log)
        {
            live.Logs.Activity.Select(new("one", log), 0, 0);
            live.Logs.Follow(live.Logs.Activity, _ => { });
        }
        Read("first");
        await Watch();
        await Watch();
        ended = true;
        await Watch();
        await Watch();
        Read("second");
        await Watch();
        Assert.Equal(["first", null, "first", null, "first", null, null, "second", null], asked);
    }

    /// <summary>One log that fails tells only its own display; the other log's lines go on.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_failed_log_holds_up_no_other_log(bool wait)
    {
        using var log = new FailureLog();
        var fake = TestHost.CreateHost();
        var wire = new StatusPairsHost(fake.Commands) { WatchLog = (watch, ct) => wait && watch.Log == "bad" ? Task.FromResult(new ApiResult(ApiResult.Unknown))
            : watch.Position == 0 ? Task.FromResult(new ApiResult(ApiResult.Ok, new Wake(1, 1, true))) : new TaskCompletionSource<ApiResult>().Task.WaitAsync(ct) };
        var source = new TestHostProxy(fake) { ReadPageHook = (q, _) => Task.FromResult(q.Log == "bad" ? new ApiResult(ApiResult.Unreadable)
            : new ApiResult(ApiResult.Ok, new LinePage([new(DateTimeOffset.Now, new(RunEventKind.Effect, "Upload", "entry", "", "ok"))], 1, null))) };
        var told = new List<(string Log, bool Failed, string Items)>();
        LogReader Display(string id) => new() { Target = new("pair", id), Deliver = e => told.Add((e.RunId, e.Error != null, string.Join("|", e.Lines.Select(line => line.Event.Path)))) };
        using var stop = new CancellationTokenSource();
        LogReader.FollowLogs(wire, source, [Display("bad"), Display("good")], stop.Token);
        Assert.Equal([("bad", true, ""), ("good", false, "entry")], told);
        stop.Cancel();
        Assert.Equal(2, told.Count);
    }

    /// <summary>Null-position recovery drains the retired log once, then stops without an extra page at equal position.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task History_commits_only_the_proved_final_boundary(bool append)
    {
        var fake = TestHost.CreateHost(global::Massdex.SyncShark.Desktop.Host.Fake.FakeHostScenario.LiveAutoSyncAndRepair);
        fake.RemoveRun("run-design-live-repair");
        var log = fake.Pairs.Single(p => p.Definition.Id == TestHost.DesignPairId).CurrentLog!;
        var paused = new TaskCompletionSource();
        long? final = null;
        var commands = new TestHostProxy(fake);
        commands.WatchHook = async (_, _) => {
            Assert.True(commands.Watches.Count <= 2);
            if (commands.Watches.Count == 2) return new(ApiResult.Ok, new Wake(2, final, true) { Closed = true, LastStatusChange = 2 });
            await paused.Task;
            return new(ApiResult.Ok, new Wake(1, null, false) { Fault = ApiResult.Unreadable });
        };
        using var vm = new global::Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel(new SynchronousDispatcher(), commands, new RecordingExternalActions());
        await vm.ApplyPairsAsync(fake.Pairs, true, requestedPair: TestHost.DesignPairId);
        var before = Assert.Single(commands.Watches).Position;
        Assert.False(vm.Snapshot);
        final = append ? fake.EmitLiveLine(log, "last", true).RecordEnd : before;
        paused.SetResult();
        Assert.Equal(new long?[] { before, null }, commands.Watches.Select(q => q.Position));
        Assert.All(commands.Watches, watch => Assert.Equal(log, watch.Log));
        Assert.Equal(append ? 2 : 1, commands.ActivityCalls.Count);
        Assert.True(vm.Snapshot);
        Assert.Null(vm.ReadError);
        Assert.Equal(0, commands.HistoryReads);
        if (append) Assert.Contains(vm.Runs, row => row.Line.Log == log && row.Line.RecordEnd == final);
    }
}
