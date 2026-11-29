using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Matches batch members in launch order, never crediting a partial or misaligned reply.</summary>
public static class DropboxReplyShapes
{
    public static IReadOnlyList<WriteResult> Batch(JsonElement reply, int count, Func<int, JsonElement, WriteResult> success)
    {
        var entries = DropboxErrors.Field(reply, Entries);
        if (entries.ValueKind == JsonValueKind.Array && entries.GetArrayLength() == count)
        {
            var results = new WriteResult[count]; int i = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                var tag = DropboxErrors.Union(entry);
                var value = tag is null ? default : DropboxErrors.Field(entry, tag);
                if (value.ValueKind != JsonValueKind.Object || tag is not (TagSuccess or TagFailure)) break;
                try { results[i] = tag == TagSuccess ? success(i, value) : DropboxErrors.Member(value); }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException) { break; }
                if (results[i].Outcome == Outcome.Lost) break;
                i++;
            }
            if (i == count) return results;
        }
        return Enumerable.Repeat(DropboxErrors.Unknown, count).ToArray();
    }
}
