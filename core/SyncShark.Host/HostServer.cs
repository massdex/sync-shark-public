using System.Runtime.CompilerServices;
using System.IO.Pipes;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using System.Text.Json;

[assembly: InternalsVisibleTo("SyncShark.Core.Tests")]

namespace SyncShark.Host;

/// <summary>Owns the one local host address through shutdown and the last admitted command.</summary>
public sealed class HostServer : IDisposable
{
    /// <summary>Signal a waiting CLI launcher without making readiness depend on its continued presence.</summary>
    public static void Ready(string[] args) {
        if (args is not [InstallerNames.HostReadyArgument]) return;
        try {
            Console.Out.WriteLine(1);
            Console.Out.Flush();
        }
        catch (IOException) { /* The initiating CLI exited. */ }
    }

    // winerror.h
    private const int BrokenPipe=109, PipeBusy=231, NoData=232, PipeNotConnected=233;
    private readonly string name;
    public HostServer() : this(PipeName.Name) { }
    internal HostServer(string name) => this.name = name;
    private NamedPipeServerStream? waiting;
    /// <summary>Claim before opening product state; authenticate any already-running instance.</summary>
    public async Task<bool> ClaimAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try {
            waiting = HostPipeAdmission.Listen(name,true);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException || e is IOException && (e.HResult & ushort.MaxValue) is HostPipeAdmission.AccessDenied or PipeBusy) {
            using var probe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await probe.ConnectAsync(SettingsParser.Load().HostPipeConnectTimeoutMilliseconds, ct);
            using var existing = PeerIdentity.AuthenticatedPeer(probe);
            if (existing is null) throw new UnauthorizedAccessException();
            return false;
        }
    }
    /// <summary>Serve authenticated calls on each connection; the dispatcher owns command semantics.</summary>
    // One function: the accept loop, its running connections and the shutdown share one order: stop intake, stop the host, then wait for the connections.
    internal async Task ServeAsync(HostApi api, Func<CancellationToken,Task> shutdown, CancellationToken ct)
    {
        if (waiting == null) throw new InvalidOperationException(nameof(ClaimAsync));
        var active = new List<Task>();
        using var intake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try {
            while (!intake.IsCancellationRequested) {
                var connected = waiting;
                try { await connected.WaitForConnectionAsync(intake.Token); }
                catch (IOException e) when ((e.HResult & ushort.MaxValue) is BrokenPipe or NoData or PipeNotConnected) {
                    waiting = HostPipeAdmission.Listen(name,false);
                    connected.Dispose();
                    continue;
                }
                waiting = HostPipeAdmission.Listen(name,false);
                foreach (var task in active.Where(t => t.IsCompleted).ToArray()) {
                    await task;
                    active.Remove(task);
                }
                // Peer authentication verifies the client's whole signed executable; run it off the accept loop so the next client can connect.
                active.Add(Task.Run(() => HandleAsync(connected)));
            }
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally {
            try {
                await intake.CancelAsync();
                await shutdown(CancellationToken.None);
            }
            finally {
                try { await Task.WhenAll(active); }
                finally { Dispose(); }
            }
        }
        async Task HandleAsync(NamedPipeServerStream pipe)
        {
            using (pipe) try {
                using var peer = PeerIdentity.AuthenticatedPeer(pipe,out var userClient);
                if (peer is null) return;
                await DispatchPeer(pipe,api,peer,userClient,intake.Token);
            } catch (Exception e) when (e is JsonException or InvalidDataException or IOException || e is OperationCanceledException && intake.IsCancellationRequested) { /* End this connection without replay. */ }
            catch (Exception e) when (e is not OutOfMemoryException) {
                LogFiles.Result(nameof(HostServer), RunLog.FailureTag(e));
            }
        }
    }
    internal static async Task DispatchPeer(Stream pipe,HostApi api,System.Diagnostics.Process peer,bool userClient,CancellationToken ct) {
        var child=await api.MatchDrive(peer);
        if(child==null && !userClient)return;
        await DispatchAsync(pipe, api, ct,child==null?null:new HostApi.DrivePeer(api,child,pipe));
    }
    internal static async Task DispatchAsync(Stream pipe, HostApi api, CancellationToken ct,HostApi.DrivePeer? child=null) {
        while (true) {
            var request = await PipeFrame.ReadAsync(pipe,ct);
            if (request[0] != PipeFrame.Call) return;
            using var commandStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watcher = WatchEarlyInput(pipe,commandStop);
            ApiResult result;
            try {
                Task Send(object? page)=>PipeFrame.WriteAsync(pipe,ApiWire.Frame(PipeFrame.Output,page),ct);
                result = child==null ? await api.Call(request,commandStop.Token,Send) : await child.Call(request,commandStop.Token,Send);
            }
            catch(OperationCanceledException) when(commandStop.IsCancellationRequested){result=new(ApiResult.Partial);}
            finally {
                await commandStop.CancelAsync();
                await watcher;
            }
            if (await watcher) return;
            var reply = ApiWire.ResultFrame(result);
            await PipeFrame.WriteAsync(pipe,reply,ct.IsCancellationRequested && result.IsOk() ? CancellationToken.None : ct);
            if (ct.IsCancellationRequested) return;
        }
    }
    private static async Task<bool> WatchEarlyInput(Stream pipe,CancellationTokenSource stop) {
        try {
            var signal=new byte[1];
            int count=await pipe.ReadAsync(signal,stop.Token);
            await stop.CancelAsync();
            return count==0 || signal[0]!=PipeFrame.Cancel;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return false; }
        catch (IOException) { }
        await stop.CancelAsync();
        return true;
    }
    public void Dispose() {
        waiting?.Dispose();
        waiting = null;
    }

}
