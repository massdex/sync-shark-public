using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Only a retained path-mode head contributes a previous hash; missing time is not deletion proof.</summary>
public sealed class DeletedHistory
{
    internal static async Task<DeletionRecord?> Read(DropboxApi api, string path, CancellationToken ct)
    {
        JsonElement reply;
        try { reply = await api.CallJsonAsync(ListRevisions, JsonSerializer.Serialize(new { path, mode = DropboxProtocol.Path, limit = DeletionHistoryHeadLimit }), ct,path); }
        catch (FileNotFoundException) { return null; }
        var revisions = reply.GetProperty(Entries);
        if (revisions.GetArrayLength() == 0) return null;
        string? hash = StringValue(DropboxErrors.Field(revisions[0], DropboxProtocol.ContentHash));
        var timestamp = DropboxErrors.Field(reply, ServerDeleted);
        return new(reply.GetProperty(IsDeleted).GetBoolean(), timestamp.ValueKind == JsonValueKind.String && timestamp.TryGetDateTimeOffset(out var time) ? time : null,
            hash != null && SyncShark.Dropbox.ContentHash.IsValid(hash) ? hash.ToLowerInvariant() : null);
    }
}
