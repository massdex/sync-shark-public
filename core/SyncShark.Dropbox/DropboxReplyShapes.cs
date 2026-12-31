using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Matches batch members in launch order, never crediting a partial or misaligned
/// reply.</summary>
internal static class DropboxReplyShapes
{
    // One function: one doubtful entry makes the whole reply unknown, so no entry is judged alone.
    public static IReadOnlyList<WriteResult> Batch(string launchRoute, JsonElement reply, int count,
        Func<int, JsonElement, WriteResult> success)
    {
        var entries = DropboxErrors.Field(reply, Entries);
        var upload = launchRoute is UploadSessionFinishBatch or UploadSessionAppendBatch;
        var terminal = upload ? DropboxErrors.Field(reply,
            Tag).ValueKind == JsonValueKind.Undefined : DropboxErrors.Union(reply) == TagComplete;
        if (terminal && entries.ValueKind == JsonValueKind.Array
            && entries.GetArrayLength() == count)
        {
            var results = new WriteResult[count];
            int i = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                var tag = DropboxErrors.Union(entry);
                var value = tag switch
                {
                    TagFailure => DropboxErrors.Field(entry, TagFailure),
                    TagSuccess when upload => entry,
                    TagSuccess when launchRoute is MoveBatch or CopyBatch =>
                        DropboxErrors.Field(entry, TagSuccess),
                    TagSuccess when launchRoute is CreateFolderBatch or DeleteBatch =>
                        DropboxErrors.Field(entry, Metadata),
                    _ => default
                };
                if (value.ValueKind != JsonValueKind.Object
                    || tag is not (TagSuccess or TagFailure))
                    break;
                try
                {
                    results[i] = tag == TagSuccess ? success(i,
                        value) : DropboxErrors.Member(value);
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException
                    or KeyNotFoundException or FormatException or JsonException)
                {
                    break;
                }
                if (results[i].Outcome == Outcome.Lost)
                    break;
                i++;
            }
            if (i == count)
                return results;
        }
        return Enumerable.Repeat(DropboxErrors.Unknown, count).ToArray();
    }
}
