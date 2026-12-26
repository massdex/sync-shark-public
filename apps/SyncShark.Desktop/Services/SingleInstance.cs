using System.IO.Pipes;
using System.Text;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>One global mutex per user; one current-user pipe for validated activation requests.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource stop = new();
    private readonly int connectMs;
    public bool IsFirstInstance { get; }

    internal SingleInstance(ExplorerRequest? initial, Action<ExplorerRequest?> accept, (string Mutex,string Pipe)? namesOverride = null, EngineSettings? settings = null)
    {
        connectMs = (settings ?? SettingsParser.Load()).HostPipeConnectTimeoutMilliseconds;
        var names = namesOverride ?? InstanceName.ForCurrentUser();
        pipeName = names.Pipe;
        mutex = new Mutex(false, names.Mutex, out var first);
        IsFirstInstance = first;
        if (first)
        {
            try
            {
                var server = NewServer();
                if (initial != null) accept(initial);
                _ = Listen(server, accept);
            }
            catch
            {
                Dispose();
                throw;
            }
        }
    }

    private NamedPipeServerStream NewServer() => new(pipeName,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    internal async Task Forward(ExplorerRequest? request)
    {
        using var client = new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await client.ConnectAsync(connectMs,stop.Token); }
        catch (TimeoutException) { throw new IOException(ClientText.Get(ClientKey.InstanceUnavailable)); }
        // Once connected, wait for the first instance itself: it queues the request before it answers, so giving up earlier would report an
        // accepted request as failed. The wait ends with its answer or, if it exits, with the broken pipe. Never resent.
        byte[] message = [PipeFrame.Call,..Encoding.UTF8.GetBytes(request?.Serialize() ?? "null")];
        await PipeFrame.WriteAsync(client,message,stop.Token);
        var reply = await PipeFrame.ReadAsync(client,stop.Token);
        if (!reply.AsSpan().SequenceEqual(new byte[]{PipeFrame.Result,(byte)'1'})) throw new IOException(ClientText.Get(ClientKey.InstanceUnavailable));
    }

    internal async Task Listen(NamedPipeServerStream server,Action<ExplorerRequest?> accept)
    {
        try {
            while (true) {
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                // Open the next instance before serving this one, and serve off this loop, so a concurrent launch never waits for this request.
                var connected = server;
                try { server = NewServer(); }
                catch
                {
                    connected.Dispose();
                    throw;
                }

                _ = Task.Run(() => Serve(connected,accept));
            }
        } catch (OperationCanceledException) {
            server.Dispose();
        } catch (Exception error) {
            // Nobody awaits this loop: without this line every later launch would be refused with nothing in the log.
            LogFiles.Result(nameof(SingleInstance),error.GetType().Name,detail:error.Message);
            server.Dispose();
        }
    }

    // shortcut: open requests and the queued launches they add have no cap, because only the same user's Explorer clicks reach this pipe; add a bound if any other sender is ever admitted.
    private async Task Serve(NamedPipeServerStream server,Action<ExplorerRequest?> accept)
    {
        using (server) {
            try {
                var message = await PipeFrame.ReadAsync(server,stop.Token).ConfigureAwait(false);
                if (message[0] != PipeFrame.Call) throw new InvalidDataException();
                var request = Encoding.UTF8.GetString(message.AsSpan(sizeof(byte)));
                accept(request == "null" ? null : ExplorerRequest.Deserialize(request));
                await PipeFrame.WriteAsync(server,new byte[]{PipeFrame.Result,(byte)'1'},stop.Token).ConfigureAwait(false);
                // Closing discards unread pipe data. Let the sender close after it reads the acknowledgment.
                await server.ReadAtLeastAsync(new byte[1],1,throwOnEndOfStream:false,stop.Token).ConfigureAwait(false);
            } catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or System.Text.Json.JsonException or ArgumentException) {
                // Close without acknowledging a malformed or interrupted request.
            }
        }
    }

    public void Dispose()
    {
        if (stop.IsCancellationRequested) return;
        stop.Cancel();
        mutex.Dispose();
    }
}
