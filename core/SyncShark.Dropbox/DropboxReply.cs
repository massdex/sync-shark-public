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
    /// <summary>What stands behind a text of which only the opening is kept.</summary>
    internal const string Truncated = "; Truncated";

    /// <summary>What a refusal that is longer than the given buffer means: its summary and its
    /// error. The buffer holds the opening; the rest is read into it until the error is
    /// known.</summary>
    public static async Task<JsonElement> RefusalAsync(Stream stream, byte[] buffer,
        CancellationToken ct)
    {
        var refusal = new Refusal(buffer);
        refusal.Take();
        try
        {
            while (!refusal.Done && await refusal.FillAsync(stream, ct).ConfigureAwait(false))
                refusal.Take();
        }
        // An answer that breaks off later does not take back what its opening said.
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException) { }
        return refusal.Value();
    }

    // One reading of one refusal. Texts inside the error other than its tags mean nothing and are
    // left out, so what is kept does not grow with them.
    private sealed class Refusal
    {
        private readonly byte[] buffer;
        private readonly List<byte> kept = [];
        private readonly Stack<char> open = new();
        private JsonReaderState state;
        private int filled;
        private int complete; // The part of what is kept that ends with a whole value.
        private bool keep, error, text;

        internal Refusal(byte[] buffer) => (this.buffer, filled) = (buffer, buffer.Length);

        /// <summary>The error is known, or there is more of it than any error of Dropbox
        /// has.</summary>
        internal bool Done { get; private set; }

        /// <summary>Reads the whole tokens in the buffer and moves the rest to its start.</summary>
        internal void Take()
        {
            var reader = new Utf8JsonReader(buffer.AsSpan(0, filled), isFinalBlock: false, state);
            int from = 0;
            while (reader.Read())
            {
                int start = (int)reader.TokenStartIndex;
                int end = (int)reader.BytesConsumed;
                var token = reader.TokenType;
                if (token == JsonTokenType.PropertyName && open.Count == 1)
                {
                    error = reader.ValueTextEquals(DropboxProtocol.Error);
                    keep = error || reader.ValueTextEquals(DropboxProtocol.ErrorSummary);
                    text = true;
                    from = start;
                    if (keep && kept.Count > 1)
                        kept.Add((byte)',');
                }
                else if (token == JsonTokenType.PropertyName)
                    text = reader.ValueTextEquals(DropboxProtocol.Tag);
                if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
                    open.Pop();
                else if (token is JsonTokenType.StartObject or JsonTokenType.StartArray)
                    open.Push(token == JsonTokenType.StartObject ? '}' : ']');
                if (token == JsonTokenType.StartObject && open.Count == 1)
                    kept.Add((byte)'{');
                else if (keep && open.Count > 0)
                    Keep(from, start, end, token == JsonTokenType.String && !text);
                if (token != JsonTokenType.PropertyName)
                {
                    complete = kept.Count;
                    Done |= error && open.Count == 1 || complete > buffer.Length;
                }
                from = end;
            }
            state = reader.CurrentState;
            int taken = (int)reader.BytesConsumed;
            filled -= taken;
            Array.Copy(buffer, taken, buffer, 0, filled);
        }

        // The bytes from the last token on hold the comma before this one.
        private void Keep(int from, int start, int end, bool empty)
        {
            kept.AddRange(new ReadOnlySpan<byte>(buffer, from, (empty ? start : end) - from));
            if (empty)
                kept.AddRange("\"\""u8);
        }

        /// <summary>Reads on behind the rest in the buffer; false at the end of the
        /// answer.</summary>
        internal async Task<bool> FillAsync(Stream stream, CancellationToken ct)
        {
            if (filled == buffer.Length)
                return await CutAsync(stream, ct).ConfigureAwait(false);
            int read = await stream.ReadAsync(buffer.AsMemory(filled), ct).ConfigureAwait(false);
            filled += read;
            return read > 0;
        }

        // The buffer is full with one text that goes on: keep its opening, at most half a buffer,
        // and read past the rest of it.
        private async Task<bool> CutAsync(Stream stream, CancellationToken ct)
        {
            int half = buffer.Length / 2;
            int quote = Array.IndexOf(buffer, (byte)'"', 0, half);
            if (quote < 0)
                throw new JsonException();
            int end = quote + 1;
            // Up to the first escape or letter of several bytes, so that none is cut in two.
            while (end < half && buffer[end] != '\\' && char.IsAscii((char)buffer[end]))
                end++;
            bool escaped = false;
            for (int i = end; i < filled; i++)
                escaped = buffer[i] == '\\' && !escaped;
            int rest = end + Truncated.Length;
            while (await stream.ReadAsync(buffer.AsMemory(rest), ct).ConfigureAwait(false) is > 0
                and var read)
            {
                filled = rest + read;
                for (int i = rest; i < filled; i++)
                {
                    if (buffer[i] == '"' && !escaped)
                    {
                        Encoding.UTF8.GetBytes(Truncated, buffer.AsSpan(end));
                        filled -= i - rest;
                        Array.Copy(buffer, i, buffer, rest, filled - rest);
                        return true;
                    }
                    escaped = buffer[i] == '\\' && !escaped;
                }
            }
            return false;
        }

        /// <summary>What was kept, with the objects and lists that are still open closed behind the
        /// last whole value; undefined when the answer is no object.</summary>
        internal JsonElement Value()
        {
            if (kept.Count == 0)
                return default;
            kept.RemoveRange(complete, kept.Count - complete);
            return JsonSerializer.Deserialize<JsonElement>(Encoding.UTF8.GetString(kept.ToArray())
                + (keep && open.Count > 0 ? string.Concat(open) : "}"));
        }
    }
}
