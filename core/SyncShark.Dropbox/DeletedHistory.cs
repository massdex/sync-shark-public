using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Only a retained path-mode head contributes a previous hash; missing time is not
/// deletion proof.</summary>
internal static class DeletedHistory
{
    internal static async Task<DeletionRecord?> Read(DropboxApi api, string path,
        CancellationToken ct)
    {
        var result = await Page(api, path, DeletionHistoryHeadLimit, ct);
        if (result is not { } reply)
            return null;
        var revisions = reply.GetProperty(Entries);
        if (revisions.GetArrayLength() == 0)
            return null;
        string? hash = StringValue(DropboxErrors.Field(revisions[0], DropboxProtocol.ContentHash));
        var timestamp = DropboxErrors.Field(reply, ServerDeleted);
        return new(reply.GetProperty(IsDeleted).GetBoolean(),
            timestamp.ValueKind == JsonValueKind.String
            && timestamp.TryGetDateTimeOffset(out var time) ? time : null,
            hash != null && SyncShark.Dropbox.ContentHash.IsValid(hash) ? hash.ToLowerInvariant()
                : null);
    }
    private static async Task<JsonElement?> Page(DropboxApi api, string path, int limit,
        CancellationToken ct)
    {
        try
        {
            return await api.CallJsonAsync(ListRevisions, JsonSerializer.Serialize(new
            {
                path,
                mode = DropboxProtocol.Path,
                limit
            }), ct, path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
    internal static async Task<RevisionList> List(DropboxApi api, string path, CancellationToken ct)
    {
        // files.stone ListRevisionsArg.limit: at most 100 retained revisions.
        const int retainedRevisions = 100;
        if (await Page(api, path, retainedRevisions, ct) is not { } page)
            return new(false, [], false);
        return new(page.GetProperty(IsDeleted).GetBoolean(),
            page.GetProperty(Entries).EnumerateArray().Select(m =>
            new RevisionEntry(DropboxEntries.Required(m, Rev),
                m.GetProperty(ServerModified).GetDateTimeOffset().ToUnixTimeSeconds(),
                m.GetProperty(Size).GetInt64())).ToArray(), page.GetProperty(HasMore).GetBoolean());
    }
    // One function: the version is looked up and restored under the same commit gate.
    internal static async Task<WriteResult> RestoreFile(DropboxApi api, string path, string? rev,
        CancellationToken cancellation)
    {
        WriteResult? r;
        // null: the account paused during the head read; give the gate back, wait outside it,
        // re-read the head.
        while ((r = await api.CommitAsync<WriteResult?>(async ct =>
        {
            // The gate orders our own commits; Dropbox restore has no condition for absence against
            // another client.
            if (rev == null)
            {
                var reply = await Page(api, path, DeletionHistoryHeadLimit, ct);
                if (reply == null || reply.Value.GetProperty(Entries).GetArrayLength() == 0)
                    return DropboxErrors.Failure(Outcome.Permanent, TextKey.FilesRestoreNoHistory);
                if (!reply.Value.GetProperty(IsDeleted).GetBoolean())
                    return DropboxErrors.Failure(Outcome.Permanent, TextKey.FilesRestoreLive);
                if (api.Limiter.Remaining(string.Empty, false) > TimeSpan.Zero)
                    return null;
                rev = DropboxEntries.Required(reply.Value.GetProperty(Entries)[0], Rev);
            }
            var (body, failure) = await api.WriteAsync(DropboxProtocol.Restore,
                JsonSerializer.Serialize(new
            {
                path,
                rev
            }), null, ct);
            if (failure != null)
                return failure;
            try
            {
                return api.Confirmed(DropboxProtocol.Restore, body,
                    [DropboxEntries.Written(body, path, TagFile)])[0];
            }
            catch (Exception e) when (e is InvalidDataException or KeyNotFoundException
                or JsonException or InvalidOperationException)
            {
                return api.Unclear(DropboxProtocol.Restore, DropboxErrors.Answer(e));
            }
        }, cancellation).ConfigureAwait(false)) is null) { }
        return r;
    }
}
