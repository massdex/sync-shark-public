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
    private static readonly int TimeoutMs = SettingsParser.Load().HostPipeConnectTimeoutMilliseconds;
    public bool IsFirstInstance { get; }

    internal SingleInstance(ExplorerRequest? initial, Action<ExplorerRequest?> accept, (string Mutex,string Pipe)? namesOverride = null)
    {
        var names = namesOverride ?? InstanceName.ForCurrentUser();
        pipeName = names.Pipe;
        mutex = new Mutex(false, names.Mutex, out var first);
        IsFirstInstance = first;
        if (first)
        {
            try { var server = NewServer(); if (initial != null) accept(initial); _ = Listen(server, accept); }
            catch { Dispose(); throw; }
        }
    }

    private NamedPipeServerStream NewServer() => new(pipeName,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    internal async Task Forward(ExplorerRequest? request)
    {
        using var client = new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        // One attempt from connect to acknowledgement: a first instance that accepts but never answers cannot hold this launch open. Never resent.
        using var attempt = new CancellationTokenSource(TimeoutMs);
        byte[] reply;
        try {
            await client.ConnectAsync(attempt.Token);
            byte[] message = [PipeFrame.Call,..Encoding.UTF8.GetBytes(request?.Serialize() ?? "null")];
            await PipeFrame.WriteAsync(client,message,attempt.Token);
            reply = await PipeFrame.ReadAsync(client,attempt.Token);
        } catch (OperationCanceledException) { reply = []; } // No acknowledgement: the same refusal as a wrong reply.
        if (!reply.AsSpan().SequenceEqual(new byte[]{PipeFrame.Result,(byte)'1'})) throw new IOException(ClientText.Get(ClientKey.InstanceUnavailable));
    }

    private async Task Listen(NamedPipeServerStream server,Action<ExplorerRequest?> accept)
    {
        try {
            while (true) {
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                // Open the next instance before serving this one, and serve off this loop, so a concurrent launch never waits for this request.
                var connected = server;
                try { server = NewServer(); } catch { connected.Dispose(); throw; }
                _ = Task.Run(() => Serve(connected,accept));
            }
        } catch (OperationCanceledException) { server.Dispose(); }
    }

    // shortcut: accepted launches queue without a cap, because only the same user's Explorer clicks reach this pipe; add a bound if any other sender is ever admitted.
    private async Task Serve(NamedPipeServerStream server,Action<ExplorerRequest?> accept)
    {
        // The sender's one attempt runs from before its connect to the acknowledgement, so no connection is worth holding longer.
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        attempt.CancelAfter(TimeoutMs);
        using (server) {
            try {
                var message = await PipeFrame.ReadAsync(server,attempt.Token).ConfigureAwait(false);
                if (message[0] != PipeFrame.Call) throw new InvalidDataException();
                var request = Encoding.UTF8.GetString(message.AsSpan(sizeof(byte)));
                accept(request == "null" ? null : ExplorerRequest.Deserialize(request));
                await PipeFrame.WriteAsync(server,new byte[]{PipeFrame.Result,(byte)'1'},attempt.Token).ConfigureAwait(false);
                // Closing discards unread pipe data. Let the sender close after it reads the acknowledgment.
                await server.ReadAtLeastAsync(new byte[1],1,throwOnEndOfStream:false,attempt.Token).ConfigureAwait(false);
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
