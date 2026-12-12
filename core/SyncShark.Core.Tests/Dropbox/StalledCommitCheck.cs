using System.Net;
using System.Net.Sockets;
using System.Text;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class StalledCommitCheck
{
    internal static async Task Run()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        var ct = stop.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var local = new Uri($"http://{listener.LocalEndpoint}/");
        var clock = new FakeTimeProvider();
        using var transport = DropboxHttp.CreateClient(SettingsParser.Load() with { Clock = clock });
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (request, token) => {
            using var wire = new HttpRequestMessage(request.Method, new Uri(local, request.RequestUri!.PathAndQuery)) { Content = request.Content };
            return await transport.SendAsync(wire, HttpCompletionOption.ResponseHeadersRead, token);
        }));
        var api = DropboxProviderChecks.BoundApi(http, clock);
        const string body = "{\"entries\":[]}";
        var metadata = Routes.Endpoint(DropboxProtocol.GetMetadata).AbsolutePath;
        var finish = Routes.Endpoint(DropboxProtocol.UploadSessionFinishBatch).AbsolutePath;
        var warm = api.CallJsonAsync(DropboxProtocol.GetMetadata, "{}", ct);
        using var connection = await listener.AcceptTcpClientAsync(ct);
        using var reader = new StreamReader(connection.GetStream(), Encoding.ASCII);
        await ExpectRequest(reader, metadata, "{}", ct);
        await Reply(connection, ct);
        await warm;

        var commit = api.CommitAsync(token => api.WriteAsync(DropboxProtocol.UploadSessionFinishBatch, body, null, token), ct);
        await ExpectRequest(reader, finish, body, ct);
        var entered = false;
        var next = api.CommitAsync(token => {
            entered = true;
            return api.CallJsonAsync(DropboxProtocol.GetMetadata, "{}", token);
        }, ct);
        Check.Require(!entered, "commit gate was not held");
        // Keep the peer open and silent. Only transport inactivity may free this commit.
        Check.Require(clock.AdvanceToNextTimer(), "stalled commit had no inactivity timer");
        Check.Require((await commit.WaitAsync(ct)).Failure?.Outcome == Outcome.Lost, "missing commit reply was not uncertain");
        using var replacement = await listener.AcceptTcpClientAsync(ct);
        using var replacementReader = new StreamReader(replacement.GetStream(), Encoding.ASCII);
        await ExpectRequest(replacementReader, metadata, "{}", ct); // A replayed commit is not metadata.
        await Reply(replacement, ct);
        await next.WaitAsync(ct);
    }

    private static async Task ExpectRequest(StreamReader reader, string path, string body, CancellationToken ct)
    {
        Check.Require(await reader.ReadLineAsync(ct) == $"POST {path} HTTP/1.1", "unexpected request or replayed commit");
        while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
        var received = new char[body.Length];
        Check.Require(await reader.ReadBlockAsync(received.AsMemory(), ct) == received.Length && new string(received) == body,
            "peer did not receive the complete request body");
    }

    private static ValueTask Reply(TcpClient peer, CancellationToken ct) =>
        peer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n{}"u8.ToArray(), ct);
}
