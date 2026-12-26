using System.IO;
using System.IO.Pipes;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>A second launch forwarding to the first instance, and the first instance's listener.</summary>
public sealed class SingleInstanceTests
{
    private static (string Mutex, string Pipe) Names() => ("Local\\" + Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));

    private static NamedPipeServerStream Server(string pipe, int instances = 1) =>
        new(pipe, PipeDirection.InOut, instances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    // The first instance took the launch of the second one and has not answered yet.
    private static async Task WhileTheLaunchWaits(Func<string, NamedPipeServerStream, Task, CancellationToken, Task> check)
    {
        var names = Names();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var first = new Mutex(false, names.Mutex, out _);
        using var server = Server(names.Pipe);
        using var second = new SingleInstance(null, _ => { }, names);
        Assert.False(second.IsFirstInstance);
        var forwarding = second.Forward(null);
        await server.WaitForConnectionAsync(limit.Token);
        await check(names.Pipe, server, forwarding, limit.Token);
    }

    /// <summary>The limit is for opening the pipe: an accepted launch whose answer comes later is not reported as failed.</summary>
    [Fact]
    public Task An_answer_later_than_the_connect_limit_still_completes_the_launch() => WhileTheLaunchWaits(async (pipe, server, forwarding, limit) =>
    {
        Assert.Equal(PipeFrame.Call, (await PipeFrame.ReadAsync(server, limit))[0]);
        // The only pipe instance is taken, so this probe waits out twice the connect limit.
        using var probe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
        var connect = SettingsParser.Load().HostPipeConnectTimeoutMilliseconds;
        await Assert.ThrowsAsync<TimeoutException>(() => probe.ConnectAsync(connect + connect, limit));
        await PipeFrame.WriteAsync(server, new byte[] { PipeFrame.Result, (byte)'1' }, limit);
        await forwarding.WaitAsync(limit);
    });

    /// <summary>The wait for an answer ends with the first instance, not with a clock.</summary>
    [Fact]
    public Task A_first_instance_that_exits_without_an_answer_ends_the_launch_with_an_error() => WhileTheLaunchWaits(async (_, server, forwarding, limit) =>
    {
        server.Dispose();
        await Assert.ThrowsAnyAsync<IOException>(() => forwarding.WaitAsync(limit));
    });

    /// <summary>A first instance that cannot open its next connection leaves that failure in the app log.</summary>
    [Fact]
    public void A_stopped_listener_is_logged()
    {
        using var log = new FailureLog();
        var names = Names();
        // The pipe allows two connections. One is taken, so the first instance gets the other and has none left for the launch after it.
        using var taken = Server(names.Pipe, instances: 2);
        using var other = Client(names.Pipe);
        NamedPipeClientStream? launch = null;
        // The launch connects before the instance starts to listen, so the listener has ended when the instance is made.
        using var owner = new SingleInstance(new("open", @"C:\Pair"), _ => launch = Client(names.Pipe), names);
        launch!.Dispose();
        var line = Assert.Single(log.Lines());
        Assert.Contains("\t" + nameof(SingleInstance) + "\t", line);
        Assert.Contains(nameof(IOException), line);
    }

    private static NamedPipeClientStream Client(string pipe)
    {
        var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        client.Connect(SettingsParser.Load().HostPipeConnectTimeoutMilliseconds);
        return client;
    }
}
