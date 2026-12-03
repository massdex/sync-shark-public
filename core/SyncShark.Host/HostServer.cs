using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.AccessControl;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

[assembly: InternalsVisibleTo("SyncShark.Core.Tests")]

namespace SyncShark.Host;

/// <summary>Owns the one local host address through shutdown and the last admitted command.</summary>
public sealed class HostServer : IDisposable
{
    /// <summary>Signal a waiting CLI launcher without making readiness depend on its continued presence.</summary>
    public static void Ready(string[] args) {
        if (args is not [InstallerNames.HostReadyArgument]) return;
        try { Console.Out.WriteLine(1); Console.Out.Flush(); }
        catch (IOException) { /* The initiating CLI exited. */ }
    }

    private readonly string name;
    public HostServer() : this(PipeName.Name) { }
    internal HostServer(string name) => this.name = name;
    private NamedPipeServerStream? waiting;
    private NamedPipeServerStream Listen(bool first)
    {
        // .NET 8 NamedPipeServerStream.Windows passes PipeOptions as open flags, not pipe modes.
        // Match its CurrentUserOnly DACL and owner; reject network clients in CreateNamedPipeW itself.
        using var identity=WindowsIdentity.GetCurrent();
        var owner=identity.Owner ?? throw new UnauthorizedAccessException();
        var security=new PipeSecurity();
        security.SetOwner(owner);
        security.AddAccessRule(new PipeAccessRule(owner,PipeAccessRights.FullControl,AccessControlType.Allow));
        var pinned=GCHandle.Alloc(security.GetSecurityDescriptorBinaryForm(),GCHandleType.Pinned);
        try {
            var attributes=new SecurityAttributes { Length=Marshal.SizeOf<SecurityAttributes>(), Descriptor=pinned.AddrOfPinnedObject(), Inherit=0 };
            var options=PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
            const uint RejectRemoteClients=0x8; // winbase.h PIPE_REJECT_REMOTE_CLIENTS; byte type/read mode and WAIT are zero.
            var handle=CreateNamedPipe(@"\\.\pipe\"+name,(int)options | (int)PipeDirection.InOut,RejectRemoteClients,
                byte.MaxValue,0,0,0,ref attributes); // winbase.h PIPE_UNLIMITED_INSTANCES; system-default buffers and wait.
            try {
                if(handle.IsInvalid) {
                    int hr=Marshal.GetHRForLastWin32Error();
                    var error=new Win32Exception(hr & ushort.MaxValue);
                    if(error.NativeErrorCode==5) throw new UnauthorizedAccessException(error.Message,error); // winerror.h ERROR_ACCESS_DENIED
                    throw new IOException(error.Message,hr);
                }
                return new NamedPipeServerStream(PipeDirection.InOut,true,false,handle);
            } catch {handle.Dispose();throw;}
        } finally {pinned.Free();}
    }
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Length; public nint Descriptor; public int Inherit; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern SafePipeHandle CreateNamedPipe(string name,int openMode,uint pipeMode,uint instances,uint output,uint input,uint timeout,ref SecurityAttributes attributes);

    /// <summary>Claim before opening product state; authenticate any already-running instance.</summary>
    public async Task<bool> ClaimAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { waiting = Listen(true); return true; }
        // winerror.h HRESULT_CODE: ERROR_ACCESS_DENIED or ERROR_PIPE_BUSY.
        catch (Exception e) when (e is UnauthorizedAccessException || e is IOException && (e.HResult & ushort.MaxValue) is 5 or 231) {
            using var probe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await probe.ConnectAsync(SettingsParser.Load().HostPipeConnectTimeoutMilliseconds, ct);
            using var existing = PeerIdentity.AuthenticatedPeer(probe);
            if (existing is null) throw new UnauthorizedAccessException();
            return false;
        }
    }
    /// <summary>Serve one authenticated command per connection; the dispatcher owns command semantics.</summary>
    internal async Task ServeAsync(Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> execute, Func<CancellationToken,Task> shutdown, CancellationToken ct, HostApi? api = null)
    {
        if (waiting == null) throw new InvalidOperationException(nameof(ClaimAsync));
        var active = new List<Task>(); using var intake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try {
            while (!intake.IsCancellationRequested) {
                var connected = waiting;
                try { await connected.WaitForConnectionAsync(intake.Token); }
                // winerror.h HRESULT_CODE: ERROR_BROKEN_PIPE, ERROR_NO_DATA, ERROR_PIPE_NOT_CONNECTED.
                catch (IOException e) when ((e.HResult & ushort.MaxValue) is 109 or 232 or 233) { waiting = Listen(false); connected.Dispose(); continue; }
                waiting = Listen(false);
                foreach (var task in active.Where(t => t.IsCompleted).ToArray()) { await task; active.Remove(task); }
                active.Add(HandleAsync(connected));
            }
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally {
            try { await intake.CancelAsync(); await shutdown(CancellationToken.None); }
            finally { try { await Task.WhenAll(active); } finally { Dispose(); } }
        }
        async Task HandleAsync(NamedPipeServerStream pipe)
        {
            using (pipe) try {
                using var peer = PeerIdentity.AuthenticatedPeer(pipe);
                if (peer is null) return;
                await DispatchAsync(pipe, execute, intake.Token, api);
            } catch (Exception e) when (e is JsonException or InvalidDataException or IOException || e is OperationCanceledException && intake.IsCancellationRequested) { /* End this connection without replay. */ }
            catch (Exception e) when (e is not OutOfMemoryException) {
                Console.Error.WriteLine(RunLog.FailureTag(e));
            }
        }
    }
    /// <summary>Read one command from an authenticated stream and send its output and terminal status.</summary>
    internal static async Task DispatchAsync(Stream pipe, Func<string[],TextWriter,TextWriter,CancellationToken,Task<int>> execute, CancellationToken ct, HostApi? api = null)
    {
        var request = await PipeFrame.ReadAsync(pipe, ct);
        if (request[0] == PipeFrame.Call && api != null) { await ServeCalls(pipe,request,api,ct); return; }
        if (request[0] != PipeFrame.Arguments) return;
        var args = JsonSerializer.Deserialize<string[]>(request.AsSpan(1));
        if (args == null || args.Any(a => a == null)) return;
        await PipeFrame.WriteAsync(pipe, new byte[] {PipeFrame.Accepted}, ct);
        using var command = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var gate = new SemaphoreSlim(1);
        using var output = new Writer(pipe, PipeFrame.Output, gate, command);
        using var error = new Writer(pipe, PipeFrame.Error, gate, command);
        var disconnected = WatchDisconnectAsync();
        try {
            int code;
            try { code = await execute(args, output, error, command.Token); }
            catch (OperationCanceledException) when (command.IsCancellationRequested) { return; }
            catch (Exception failure) when (failure is not OutOfMemoryException) {
                await error.WriteLineAsync(RunLog.FailureTag(failure));
                code = CliSyntax.TransientExitCode;
            }
            var exit = new byte[1 + sizeof(int)]; exit[0] = PipeFrame.Exit;
            BinaryPrimitives.WriteInt32LittleEndian(exit.AsSpan(1), code);
            // A successful stop cancels server intake before sending its own final reply.
            var stopping = ct.IsCancellationRequested && code == CliSyntax.SuccessExitCode && CliSyntax.Parse(args)?.CommandKey == CommandKeys.HostStop;
            await PipeFrame.WriteAsync(pipe, exit, stopping ? CancellationToken.None : command.Token);
        } finally { await command.CancelAsync(); await disconnected; }

        async Task WatchDisconnectAsync() {
            // After Accepted there are no more client frames. EOF or extra bytes end this command.
            try { await pipe.ReadAsync(new byte[1], command.Token); }
            catch (OperationCanceledException) when (command.IsCancellationRequested) { return; }
            catch (IOException) { }
            await command.CancelAsync();
        }
    }
    private static async Task ServeCalls(Stream pipe,byte[] request,HostApi api,CancellationToken ct) {
        while (true) {
            using var commandStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watcher = WatchEarlyInput(pipe,commandStop);
            ApiResult result;
            try { result = await api.Call(request,commandStop.Token, evt => PipeFrame.WriteAsync(pipe,ApiWire.Frame(PipeFrame.Output,evt),commandStop.Token)); }
            finally { await commandStop.CancelAsync(); await watcher; }
            if (await watcher) return;
            var reply = ApiWire.Frame(PipeFrame.Result,result);
            if (reply.Length - 1 > PipeFrame.MaximumPayload) reply = ApiWire.Frame(PipeFrame.Result,new ApiResult("unrepresentable"));
            await PipeFrame.WriteAsync(pipe,reply,ct.IsCancellationRequested && result.Status == "ok" ? CancellationToken.None : ct);
            if (ct.IsCancellationRequested) return;
            request = await PipeFrame.ReadAsync(pipe,ct);
            if (request[0] != PipeFrame.Call) return;
        }
    }
    private static async Task<bool> WatchEarlyInput(Stream pipe,CancellationTokenSource stop) {
        try { await pipe.ReadAsync(new byte[1],stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return false; }
        catch (IOException) { }
        await stop.CancelAsync(); return true;
    }
    public void Dispose() { waiting?.Dispose(); waiting = null; }
    private sealed class Writer(Stream pipe, byte kind, SemaphoreSlim gate, CancellationTokenSource command) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        // UTF-8 needs at most 3 bytes per UTF-16 code unit (RFC 3629).
        private const int Utf8BytesPerUtf16Unit = 3;
        public override void Write(char value) => Write(value.ToString());
        public override void Write(string? value) => WriteAsync(value).GetAwaiter().GetResult();
        public override Task WriteLineAsync(string? value) => WriteAsync(value + NewLine);
        public override Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            return WriteLineAsync(value.ToString());
        }
        public override async Task WriteAsync(string? value) {
            if (string.IsNullOrEmpty(value)) return;
            var ct = command.Token;
            await gate.WaitAsync(ct);
            try {
                int offset = 0;
                while (offset < value.Length) {
                    int chars = Math.Min(value.Length - offset, PipeFrame.MaximumPayload / Utf8BytesPerUtf16Unit);
                    if (offset + chars < value.Length && char.IsHighSurrogate(value[offset + chars - 1])) chars--;
                    var message = new byte[1 + Encoding.GetByteCount(value.AsSpan(offset,chars))]; message[0] = kind;
                    Encoding.GetBytes(value.AsSpan(offset,chars), message.AsSpan(1));
                    await PipeFrame.WriteAsync(pipe, message, ct); offset += chars;
                }
            } catch (IOException) { await command.CancelAsync(); throw; }
            finally { gate.Release(); }
        }
    }
}
