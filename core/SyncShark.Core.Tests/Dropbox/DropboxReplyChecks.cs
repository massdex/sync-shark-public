using System.Text.Json;
using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxReplyChecks
{
    private sealed class Chunked(byte[] bytes) : HttpContent
    {
        protected override bool TryComputeLength(out long length) {length=0;return false;}
        protected override Task SerializeToStreamAsync(Stream stream,System.Net.TransportContext? context) => throw new InvalidOperationException("chunked JSON was buffered");
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(bytes));
    }
    public static async Task Run()
    {
        using var empty = new ByteArrayContent([]); using var value = new StringContent("null"); using var invalid = new StringContent("{}{}");
        Check.Require((await DropboxReply.ReadAsync(empty, default)).ValueKind == JsonValueKind.Undefined, "empty is void");
        Check.Require((await DropboxReply.ReadAsync(value, default)).ValueKind == JsonValueKind.Null, "JSON null is a value");
        using var chunked=new Chunked("[1]"u8.ToArray()); using var voidBody=new Chunked([]);
        Check.Require((await DropboxReply.ReadAsync(chunked,default))[0].GetInt32()==1 && (await DropboxReply.ReadAsync(voidBody,default)).ValueKind==JsonValueKind.Undefined,"chunked JSON or void misread");
        using var blank = new StringContent("  ");
        try { await DropboxReply.ReadAsync(blank,default);throw new InvalidDataException("whitespace became void"); } catch(JsonException) { }
        try { await DropboxReply.ReadAsync(invalid, default); throw new InvalidDataException("trailing JSON accepted"); } catch (JsonException) { }
    }
}
