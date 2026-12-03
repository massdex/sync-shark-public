extern alias cli;
using System.IO.Pipes;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostServerChecks
{
    public static async Task Run()
    {
        Check.Require(PeerIdentity.ExpectedImage(InstallerNames.DesktopExecutable, true) &&
            !PeerIdentity.ExpectedImage(InstallerNames.DesktopExecutable, false) && !PeerIdentity.ExpectedImage(InstallerNames.HostExecutable, true),
            "signed image names must match their side of the pipe");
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

        await StartingHost();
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
    private static async Task StartingHost() {
        await using var f = new HostContractChecks.Fixture();
        var api = new HostApi(f.Host,f.Commands);
        var name = Guid.NewGuid().ToString("N");
        using var multiple = new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var remote = Client(name); var wait = multiple.WaitForConnectionAsync(); await remote.ConnectAsync(); await wait;
        using var lifetime = new CancellationTokenSource();
        async Task<string> CliCall(params string[] args) {
            using var output = new StringWriter(); using var error = new StringWriter();
            var invocation = cli::SyncShark.Cli.Shared.CliSyntax.Parse(args)!;
            var result = await new cli::SyncShark.Cli.CliExchange(remote,invocation,output,error,default).Run();
            Check.Require(result == (0,true),error.ToString()); return output.ToString();
        }
        var pause = CliCall("pause");
        await Answer(multiple,pause,api,f,"host.get"); await Answer(multiple,pause,api,f,"host.watch");
        var handlingCalls = HostServer.DispatchAsync(multiple,(_,_,_,_) => throw new InvalidOperationException(),lifetime.Token,api);
        await pause; Check.Require(f.Host.AllPaused,"First command did not run after readiness");
        foreach (var method in new[]{"host.get","unknown"}) {
            var result = await ApiExchange.Send(remote,method,new Empty(),null,default);
            Check.Require(result.Status == (method == "host.get" ? "ok" : "unsupported"),"Second exchange not validated");
        }
        Check.Require(await CliCall("status") == Text.Get(TextKey.NoPairsYet) + Environment.NewLine,"Typed status lost its empty presentation");
        var pair = await f.Add("First");
        await CliCall("notices","exclude","--pair",pair.Id,"--side","dropbox","--rel","Child");
        var rule = f.Host.Store!.Pairs.Find(pair.Id)!.Rules.Exclusions.Single();
        Check.Require(rule.Side == Side.Remote && await CliCall("pairs","exclusions","--pair",pair.Id) == CommandText.Excluded(rule) + Environment.NewLine,
            "Notice alias did not round-trip the remote exclusion and released text");
        remote.Dispose(); try { await handlingCalls; } catch (IOException) { }
    }
    private static async Task Answer(Stream multiple, Task pause, HostApi api, HostContractChecks.Fixture f, string method) {
        var reading = PipeFrame.ReadAsync(multiple,default);
        if (await Task.WhenAny(reading,pause) == pause) throw new InvalidDataException("Command ended before readiness");
        var frame = await reading;
        var call = JsonSerializer.Deserialize<ApiCall>(frame.AsSpan(1),ApiWire.Json)!;
        Check.Require(call.Method == method,"Mutation overtook startup");
        var result = api.Call(frame,default);
        if (call.Params.TryGetProperty("generation",out _)) {
            Check.Require(!result.IsCompleted,"Starting host rejected the readiness watch");
            await f.Start();
        }
        await PipeFrame.WriteAsync(multiple,ApiWire.Frame(PipeFrame.Result,await result),default);
    }
    private static NamedPipeClientStream Client(string name) => new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
}
