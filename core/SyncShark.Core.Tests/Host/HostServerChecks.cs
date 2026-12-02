using System.IO.Pipes;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostServerChecks
{
    public static async Task Run()
    {
        string name = Guid.NewGuid().ToString("N");
        using (var owner = new HostServer(name)) {
            Check.Require(await owner.ClaimAsync(default), "first listener did not claim isolated pipe");
            using var contender = new HostServer(name);
            try { await contender.ClaimAsync(default); throw new InvalidDataException("unauthenticated incumbent accepted"); }
            catch (UnauthorizedAccessException) { }
        }
        using (var owner = new HostServer(name)) {
            Check.Require(await owner.ClaimAsync(default), "released pipe was not available");
            using var occupant = Client(name);
            await occupant.ConnectAsync();
            using var contender = new HostServer(name);
            try { await contender.ClaimAsync(default); throw new InvalidDataException("busy address admitted a second host"); }
            catch (TimeoutException) { }
        }
        using var ownerAgain = new HostServer(name);
        Check.Require(await ownerAgain.ClaimAsync(default), "released address could not be reclaimed");
        using var stop = new CancellationTokenSource();
        bool dispatched = false;
        var serving = ownerAgain.ServeAsync((a,o,e,ct) => { dispatched = true; return Task.FromResult(0); }, _ => Task.CompletedTask, stop.Token);
        using (var unsigned = Client(name)) {
            await unsigned.ConnectAsync();
            try { Check.Require(await unsigned.ReadAsync(new byte[1]) == 0, "unauthenticated client received a frame"); }
            catch (IOException) { }
        }
        stop.Cancel(); await serving;
        Check.Require(!dispatched, "unverified peer dispatched a command");

        // Exercise the admitted protocol on a disposable pipe, never the installed host address.
        name = Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = Client(name);
        var connected = pipe.WaitForConnectionAsync(); await client.ConnectAsync(); await connected;
        int mutations = 0; var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handling = HostServer.DispatchAsync(pipe, async (_,_,_,ct) => {
            mutations++; entered.SetResult(); await Task.Delay(Timeout.Infinite, ct); return 0;
        }, default);
        byte[] request = [PipeFrame.Arguments, ..JsonSerializer.SerializeToUtf8Bytes(new[] { "repair" })];
        await PipeFrame.WriteAsync(client, request, default);
        Check.Require((await PipeFrame.ReadAsync(client, default))[0] == PipeFrame.Accepted, "missing Accepted frame");
        await entered.Task; client.Dispose(); await handling;
        Check.Require(mutations == 1, "disconnect replayed the accepted mutation");
    }
    private static NamedPipeClientStream Client(string name) => new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
}
