using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxReplyChecks
{
    private sealed class Chunked(byte[] bytes) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
        protected override Task SerializeToStreamAsync(Stream stream,
            System.Net.TransportContext? context) =>
            throw new InvalidOperationException("chunked JSON was buffered");
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken ct) =>
            Task.FromResult<Stream>(new MemoryStream(bytes));
    }
    private static async Task<(Outcome Outcome, object? Value)> Read(HttpContent reply)
    {
        using var http = new HttpClient(new ReplyWire((_, _) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = reply
            })));
        return await Provider(http).CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null,
            default);
    }

    public static async Task Run()
    {
        Check.Require(await Read(new ByteArrayContent([])) is (Outcome.Done, null),
            "empty is void");
        Check.Require(await Read(new StringContent("null"))
            is (Outcome.Done, JsonElement { ValueKind: JsonValueKind.Null }),
            "JSON null is a value");
        Check.Require(await Read(new Chunked("[1]"u8.ToArray()))
            is (Outcome.Done, JsonElement { ValueKind: JsonValueKind.Array } list)
            && list[0].GetInt32() == 1
            && await Read(new Chunked([])) is (Outcome.Done, null), "chunked JSON or void misread");
        Check.Require((await Read(new StringContent("  "))).Outcome == Outcome.Transient,
            "whitespace became void");
        Check.Require((await Read(new StringContent("{}{}"))).Outcome == Outcome.Transient,
            "trailing JSON accepted");
    }
}
