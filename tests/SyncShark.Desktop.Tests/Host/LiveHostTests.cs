using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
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
        await live.WatchState(wire, fake, 1, new CancellationTokenSource());
        Assert.Equal(recover ? 1 : 0, wakes);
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
}
