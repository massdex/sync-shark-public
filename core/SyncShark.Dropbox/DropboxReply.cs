using System.IO.Pipelines;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Reads one complete JSON body. An empty body is void, not JSON null.</summary>
public static class DropboxReply
{
    public static async Task<JsonElement> ReadAsync(HttpContent content, CancellationToken ct)
    {
        var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (content.Headers.ContentLength is > 0)
            return await JsonSerializer.DeserializeAsync<JsonElement>(stream, cancellationToken: ct).ConfigureAwait(false);
        var reader = PipeReader.Create(stream, new(leaveOpen: true));
        try {
            var first = await reader.ReadAsync(ct).ConfigureAwait(false);
            reader.AdvanceTo(first.Buffer.Start);
            if (first.Buffer.IsEmpty && first.IsCompleted) return default;
            return await JsonSerializer.DeserializeAsync<JsonElement>(reader, cancellationToken: ct).ConfigureAwait(false);
        } finally { await reader.CompleteAsync().ConfigureAwait(false); }
    }
}
