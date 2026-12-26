using System.Net;
using System.Net.Sockets;
using System.Text;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class StalledCommitCheck
{
    internal static async Task Run()
    {
        var awaited = "";
        await Check.Within("a step of the stalled commit",
            ct => Stalled(step => awaited = step, ct), state: () => awaited);
    }

    private static async Task Stalled(Action<string> waitFor, CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var local = new Uri($"http://{listener.LocalEndpoint}/");
        var clock = new FakeTimeProvider();
        using var transport = DropboxHttp.CreateClient(SettingsParser.Load() with
        {
            Clock = clock
        });
        var sent = new List<string?>();
        using var http = new HttpClient(
            new DropboxProviderChecks.ReplyWire(async (request, token) =>
        {
            sent.Add(Routes.NameOf(request.RequestUri));
            using var wire = new HttpRequestMessage(request.Method,
                new Uri(local, request.RequestUri!.PathAndQuery)) { Content = request.Content };
            return await transport.SendAsync(wire, HttpCompletionOption.ResponseHeadersRead, token);
        }));
        var provider = DropboxProviderChecks.Provider(DropboxProviderChecks.BoundApi(http, clock));
        Task<(Outcome Outcome, object? Value)> Call(string route, string argument) =>
            provider.CallRouteAsync(route, argument, null, 0, null, ct);
        const string body = "{\"entries\":[]}";
        var metadata = Routes.Endpoint(DropboxProtocol.GetMetadata).AbsolutePath;
        var finish = Routes.Endpoint(DropboxProtocol.UploadSessionFinishBatch).AbsolutePath;
        var folder = Routes.Endpoint(DropboxProtocol.CreateFolder).AbsolutePath;
        var warm = Call(DropboxProtocol.GetMetadata, "{}");
        waitFor("the first request");
        using var connection = await listener.AcceptTcpClientAsync(ct);
        using var reader = new StreamReader(connection.GetStream(), Encoding.ASCII);
        await ExpectRequest(reader, metadata, "{}", ct);
        await Reply(connection, ct);
        waitFor("the first reply");
        await warm.WaitAsync(ct);

        var commit = Call(DropboxProtocol.UploadSessionFinishBatch, body);
        waitFor("the commit");
        await ExpectRequest(reader, finish, body, ct);
        var next = Call(DropboxProtocol.CreateFolder, "{}");
        Check.Require(sent.SequenceEqual([DropboxProtocol.GetMetadata,
            DropboxProtocol.UploadSessionFinishBatch]), "commit gate was not held");
        // Keep the peer open and silent. Only transport inactivity may free this commit.
        Check.Require(clock.AdvanceToNextTimer(), "stalled commit had no inactivity timer");
        waitFor("the end of the stalled commit");
        Check.Require((await commit.WaitAsync(ct)).Outcome == Outcome.Lost,
            "missing commit reply was not uncertain");
        waitFor("the commit behind it");
        using var replacement = await listener.AcceptTcpClientAsync(ct);
        using var replacementReader = new StreamReader(replacement.GetStream(), Encoding.ASCII);
        // A replayed commit is not a new folder.
        await ExpectRequest(replacementReader, folder, "{}", ct);
        await Reply(replacement, ct);
        waitFor("the reply to the commit behind it");
        await next.WaitAsync(ct);
    }

    private static async Task ExpectRequest(StreamReader reader, string path, string body,
        CancellationToken ct)
    {
        Check.Require(await reader.ReadLineAsync(ct) == $"POST {path} HTTP/1.1",
            "unexpected request or replayed commit");
        while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
        var received = new char[body.Length];
        Check.Require(await reader.ReadBlockAsync(received.AsMemory(), ct) == received.Length
            && new string(received) == body,
            "peer did not receive the complete request body");
    }

    private static ValueTask Reply(TcpClient peer, CancellationToken ct) =>
        peer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n{}"u8.ToArray(),
            ct);
}
