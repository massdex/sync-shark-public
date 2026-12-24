using System.IO.Pipelines;
using System.Text;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Reads one complete JSON body. An empty body is void, not JSON null.</summary>
internal static class DropboxReply
{
    public static async Task<JsonElement> ReadAsync(HttpContent content, CancellationToken ct)
    {
        var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (content.Headers.ContentLength is > 0)
            return await JsonSerializer.DeserializeAsync<JsonElement>(stream,
                cancellationToken: ct).ConfigureAwait(false);
        var reader = PipeReader.Create(stream, new(leaveOpen: true));
        try
        {
            var first = await reader.ReadAsync(ct).ConfigureAwait(false);
            reader.AdvanceTo(first.Buffer.Start);
            if (first.Buffer.IsEmpty && first.IsCompleted)
                return default;
            return await JsonSerializer.DeserializeAsync<JsonElement>(reader,
                cancellationToken: ct).ConfigureAwait(false);
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }
    /// <summary>What the beginning of a JSON text says: its complete values, or only the outermost
    /// ones, with the objects and lists that are still open closed behind the last one.</summary>
    public static JsonElement Opening(ReadOnlySpan<byte> text, bool outermost)
    {
        var reader = new Utf8JsonReader(text, isFinalBlock: false, state: default);
        var open = new Stack<char>();
        int end = 0;
        string close = "";
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartObject)
                open.Push('}');
            else if (reader.TokenType == JsonTokenType.StartArray)
                open.Push(']');
            else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
                open.Pop();
            if (reader.TokenType == JsonTokenType.PropertyName || outermost && open.Count > 1)
                continue;
            end = (int)reader.BytesConsumed;
            close = string.Concat(open);
        }
        return JsonSerializer.Deserialize<JsonElement>(
            Encoding.UTF8.GetString(text[..end]) + close);
    }
}
