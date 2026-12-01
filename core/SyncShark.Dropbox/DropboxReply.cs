using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Reads one complete JSON body. An empty body is void, not JSON null.</summary>
public static class DropboxReply
{
    public static async Task<JsonElement> ReadAsync(HttpContent content, CancellationToken ct)
    {
        var bytes = await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length == 0) return default;
        using var stream = new MemoryStream(bytes, writable: false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.Clone();
    }
}
