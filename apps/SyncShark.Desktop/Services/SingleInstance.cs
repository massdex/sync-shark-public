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

    private NamedPipeServerStream NewServer() => new(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    internal async Task Forward(ExplorerRequest? request)
    {
        using var client = new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeoutMs);
        await client.ConnectAsync(timeout.Token);
        byte[] message = [PipeFrame.Call,..Encoding.UTF8.GetBytes(request?.Serialize() ?? "null")];
        await PipeFrame.WriteAsync(client,message,timeout.Token);
        var reply = await PipeFrame.ReadAsync(client,timeout.Token);
        if (!reply.AsSpan().SequenceEqual(new byte[]{PipeFrame.Result,(byte)'1'})) throw new IOException(DesktopText.Get("InstanceUnavailable"));
    }

    private async Task Listen(NamedPipeServerStream server,Action<ExplorerRequest?> accept)
    {
        using (server) {
            while (!stop.IsCancellationRequested) {
                try {
                    await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    timeout.CancelAfter(TimeoutMs);
                    var message = await PipeFrame.ReadAsync(server,timeout.Token).ConfigureAwait(false);
                    if (message[0] != PipeFrame.Call) throw new InvalidDataException();
                    var payload = Encoding.UTF8.GetString(message,1,message.Length-1);
                    accept(payload == "null" ? null : ExplorerRequest.Deserialize(payload));
                    await PipeFrame.WriteAsync(server,new byte[]{PipeFrame.Result,(byte)'1'},timeout.Token).ConfigureAwait(false);
                    // Disconnect discards unread pipe data. Let the sender close after it reads the acknowledgment.
                    await server.ReadAtLeastAsync(new byte[1],1,throwOnEndOfStream:false,timeout.Token).ConfigureAwait(false);
                } catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or System.Text.Json.JsonException or ArgumentException) {
                    // Disconnect without acknowledging a malformed or interrupted request.
                } finally { if (server.IsConnected) server.Disconnect(); }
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
