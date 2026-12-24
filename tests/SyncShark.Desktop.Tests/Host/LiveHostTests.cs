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

    /// <summary>A replaced log is followed to its end while a display still reads it, and forgotten at the status read after that.</summary>
    [Fact]
    public async Task Status_reads_keep_only_current_logs_and_the_one_being_read()
    {
        var fake = TestHost.CreateHost();
        var asked = new List<(string?, string?)>();
        var wire = new StatusPairsHost(fake.Commands) { WatchLog = (watch, _) => {
            asked.Add((watch.Pair, watch.Log));
            return Task.FromResult(new ApiResult(ApiResult.Unsupported));
        } };
        using var live = new LiveHost();
        var pair = TestHost.Pair("one", "sample", @"C:\sample", "/sample", "account");
        Task Watch() => live.Logs.WatchState(wire, fake, 1, new CancellationTokenSource());
        live.Logs.Follow(live.Logs.Activity, _ => { });
        live.Logs.TrackLogs([pair with { CurrentLog = "first" }]);
        live.Logs.Activity.Select("first", 0, 0);
        live.Logs.TrackLogs([pair with { CurrentLog = "second" }]);
        await Watch();
        live.Logs.Activity.Select("second", 0, 0);
        live.Logs.TrackLogs([pair with { CurrentLog = "second" }]);
        await Watch();
        live.Logs.Activity.Select("first", 0, 0);
        await Watch();
        Assert.Equal([("one", "first"), ("one", "second"), (null, null)], asked);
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
        using var vm = new global::Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel(commands, new SynchronousDispatcher(), commands, new RecordingExternalActions());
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
