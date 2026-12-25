using System.Runtime.CompilerServices;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Reads one folder page at a time, preserving empty pages and their cursors.</summary>
internal static class DropboxListing
{
    internal static async IAsyncEnumerable<RemotePage> List(DropboxApi api, string path,
        bool includeDeleted, [EnumeratorCancellation] CancellationToken ct, bool recursive = true,
        bool retryFeed = true)
    {
        string root = PathNames.TrimDropboxRoot(path);
        var page = await api.CallJsonAsync(ListFolder, JsonSerializer.Serialize(new
        {
            path = root,
            recursive,
            include_deleted = includeDeleted,
            limit = ListPageMaximum
        }), body => Page(body, root), ct, retryFeed, path);
        while (true)
        {
            yield return page;
            if (!page.HasMore)
                yield break;
            page = await Continue(api, page.Cursor, ct, root, retryFeed);
        }
    }
    internal static Task<RemotePage> Continue(DropboxApi api, string cursor, CancellationToken ct,
        string root = "", bool retryFeed = true) =>
        api.CallJsonAsync(ListFolderContinue, JsonSerializer.Serialize(new
        {
            cursor
        }), body => Page(body, root), ct, retryFeed, root.Length == 0 ? null : root);
    private static RemotePage Page(JsonElement reply, string root)
    {
        var entries = reply.GetProperty(Entries).EnumerateArray().Select(v =>
            DropboxEntries.Parse(v)).ToArray();
        foreach (var entry in entries)
            DropboxPaths.RequireUnder(root, entry.Path);
        return new(entries, DropboxEntries.Required(reply, Cursor),
            reply.GetProperty(HasMore).GetBoolean());
    }
}
