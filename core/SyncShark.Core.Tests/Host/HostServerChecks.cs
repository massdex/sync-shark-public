extern alias cli;
using System.IO.Pipes;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class HostServerChecks
{
    private static void DriveScope() {
        Check.Require(!PeerIdentity.IsUserClient(Path.ChangeExtension(InstallerNames.DriveExecutable,"dll")) && PeerIdentity.IsUserClient(Path.ChangeExtension(InstallerNames.CliExecutable,"dll")),"Signed mount process classified as an unrestricted user client");
        var run=Path.Combine(Path.GetTempPath(),ResourceNames.NewId());var body=Path.Combine(run,ResourceNames.NewId(),SyncShark.Core.Act.DriveImages.Body);
        Check.Require(HostApi.DrivePeer.InsideRun(run,body,false) && HostApi.DrivePeer.InsideRun(run,Path.Combine(body,"file"),true) &&
            !HostApi.DrivePeer.InsideRun(run,run+"-other",false) && !HostApi.DrivePeer.InsideRun(run,Path.Combine(body,"file:other"),true),"Stage scope admits an escape or rejects its assigned body");
    }
    public static async Task Run()
    {
        Check.Require(PeerIdentity.ExpectedImage(InstallerNames.DesktopExecutable, true) &&
            !PeerIdentity.ExpectedImage(InstallerNames.DesktopExecutable, false) && !PeerIdentity.ExpectedImage(InstallerNames.HostExecutable, true),
            "signed image names must match their side of the pipe");
        DriveScope();
        using (var peer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q") {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })) {
            _ = peer!.SafeHandle;
            peer.BeginOutputReadLine(); // Keep the shell prompt out of the runner's PASS records.
            int checks = 0;
            string? Verify() => ++checks > 1 ? InstallerNames.CliExecutable : null;
            Check.Require(PeerIdentity.VerifiedRole(peer, Verify)==null && PeerIdentity.VerifiedRole(peer, Verify)==InstallerNames.CliExecutable && PeerIdentity.VerifiedRole(peer, Verify)==InstallerNames.CliExecutable && checks == 2,
                "Only a successful verification of a live peer should be reused");
            peer.StandardInput.Close(); await peer.WaitForExitAsync();
            Check.Require(PeerIdentity.VerifiedRole(peer, Verify)==null, "An exited peer retained a signature hit");
        }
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
        await using var f = new HostContractChecks.Fixture();
        var serving = ownerAgain.ServeAsync(new HostApi(f.Host,f.Commands), _ => Task.CompletedTask, stop.Token);
        using (var unsigned = Client(name)) {
            await unsigned.ConnectAsync();
            try {
                await PipeFrame.WriteAsync(unsigned, ApiWire.Frame(PipeFrame.Call,new ApiCall(ApiWire.Version,"host.get",JsonSerializer.SerializeToElement(new {}),null)),default);
                Check.Require(await unsigned.ReadAsync(new byte[1]) == 0, "unauthenticated client received a frame");
            }
            catch (IOException) { }
        }
        stop.Cancel(); await serving;

        await FileSelectionWire();
        await NoticeWire();
        await StartingHost();
    }
    private static async Task FileSelectionWire(){
        string name=Guid.NewGuid().ToString("N");
        using var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var client=Client(name);var connecting=server.WaitForConnectionAsync();await client.ConnectAsync();await connecting;
        var paths=Enumerable.Range(0,3).Select(i=>new string('x',PipeFrame.MaximumPayload/2)+i).ToArray();
        using var stop=new CancellationTokenSource();var statuses=new List<string>();
        var sending=ApiExchange.Send(client,"item.link",new ItemLink("a",paths),"instance",stop.Token,page=>{
            statuses.Add(page.GetProperty("status").GetString()!);if(statuses.Count==2)stop.Cancel();return Task.CompletedTask;});
        for(int i=0;i<2;i++){
            var frame=await PipeFrame.ReadAsync(server,default);using var json=JsonDocument.Parse(frame.AsMemory(1));
            Check.Require(json.RootElement.GetProperty("params").GetProperty("paths").EnumerateArray().Single().GetString()==paths[i],"Oversized selection lost order or duplicated an operand");
            await PipeFrame.WriteAsync(server,ApiWire.Frame(PipeFrame.Output,new ItemOutcome(paths[i],ApiResult.Ok)),default);
            if(i==1){var cancel=new byte[1];await server.ReadExactlyAsync(cancel);Check.Require(cancel[0]==PipeFrame.Cancel,"Explicit cancel closed the pipe");}
            await PipeFrame.WriteAsync(server,ApiWire.ResultFrame(new(ApiResult.Ok)),default);
        }
        Check.Require((await sending).Status==ApiResult.Partial && statuses.SequenceEqual(new[]{ApiResult.Ok,ApiResult.Ok,ApiResult.Cancelled}),"Confirmed outcomes were lost or unsent item was submitted");
    }
    private static async Task NoticeWire()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var api = new HostApi(f.Host, f.Commands); var pair = await f.AddPaused("Notices");
        const string method = "item.setIgnored", reason = nameof(TextKey.FailLocalInUse);
        await NoticeRenameChecks.Seed(f.Host.Store!, pair, [("file", reason, false)]);
        var page = new ItemList(pair.Id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: reason);
        var generation = f.Host.Generation;
        using var duplicate = JsonDocument.Parse(JsonSerializer.Serialize(page, ApiWire.Json).Insert(1, "\"view\":\"ignored\","));
        foreach (var bad in new object[] { page with { Path = "file" }, page with { Group = null }, page with { Group = "" }, page with { GroupBy = null },
            page with { GroupBy = "folder" }, page with { GroupBy = ItemList.ByCharacter }, page with { View = ItemList.OnlineOnly },
            page with { Group = nameof(TextKey.InfoAppearedOnPc) }, page with { After = "" }, page with { After = "../" }, duplicate.RootElement,
            new { page.Pair, page.View, page.GroupBy, page.Group, Ignored = true }, new { page.Pair, page.View, page.GroupBy, page.Group, Notice = reason } })
            Check.Require((await api.Call(method, bad)).Status == ApiResult.Invalid, "Invalid group mutation accepted: " + bad);
        foreach (var bad in new[] { page with { View = ItemList.Ignored }, page with { Group = nameof(TextKey.FailNameForbidden) } })
            Check.Require((await api.Call("item.retry", bad)).Status == ApiResult.Invalid, "Disallowed group Retry accepted");
        using var stop = new CancellationTokenSource(); stop.Cancel();
        try { await api.Call(ApiWire.CallFrame(method, page, api.instance), stop.Token); throw new InvalidDataException("Cancelled page dispatched"); }
        catch (OperationCanceledException) { }
        Check.Require(f.Host.Generation == generation && f.Host.Store!.Pairs.VisibleNotice(pair.Id, "file") != null, "A refused request changed state");
        var name = ResourceNames.NewId();
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = Client(name); var wait = server.WaitForConnectionAsync(); await client.ConnectAsync(); await wait;
        var sending = ApiExchange.Send(client, method, page, api.instance, default);
        var frame = await PipeFrame.ReadAsync(server, default);
        Check.Require((await api.Call(frame, default)).IsOk(), "Notice batch was not accepted");
        server.Disconnect();
        Check.Require((await sending).Status == ApiResult.Unknown && f.Host.Generation == generation + 1 && f.Host.Store!.Pairs.VisibleNotice(pair.Id, "file") == null,
            "Lost reply did not leave one committed page with unknown outcome");
        var restore = ApiWire.CallFrame(method, page with { View = ItemList.Ignored }, api.instance);
        var replacement = new HostApi(f.Host, f.Commands);
        Check.Require((await replacement.Call(restore, default)).Status == ApiResult.Stale && f.Host.Generation == generation + 1 &&
            f.Host.Store!.Pairs.VisibleNotice(pair.Id, "file") == null, "Replacement accepted the original instance's command");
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
        var handlingCalls = HostServer.DispatchAsync(multiple,api,lifetime.Token);
        await pause; // CliCall checks that the mutation returned a successful reply.
        foreach (var method in new[]{"host.get","unknown"}) {
            var result = await ApiExchange.Send(remote,method,new Empty(),null,default);
            Check.Require(result.Status == (method == "host.get" ? "ok" : "unsupported"),"Second exchange not validated");
        }
        Check.Require(await CliCall("status") == Text.Get(TextKey.NoPairsYet) + Environment.NewLine,"Typed status lost its empty presentation");
        var pair = await f.AddPaused("First");
        await NoticeRenameChecks.Seed(f.Host.Store!, pair, [("Child", nameof(TextKey.FailLocalInUse), false)]);
        await CliCall("notices","exclude","--pair",pair.Id,"--rel","Child");
        var rule = f.Host.Store!.Pairs.Find(pair.Id)!.Rules.Exclusions.Single();
        Check.Require(rule.Kept == Kept.Both && await CliCall("pairs","exclusions","--pair",pair.Id) == CommandText.Excluded(rule) + Environment.NewLine,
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
