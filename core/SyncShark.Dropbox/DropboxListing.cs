using System.Runtime.CompilerServices;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Reads one recursive page at a time, preserving empty pages and their cursors.</summary>
public sealed class DropboxListing
{
    internal static async IAsyncEnumerable<RemotePage> List(DropboxApi api, string path, bool includeDeleted, [EnumeratorCancellation] CancellationToken ct)
    {
        string root = PathNames.TrimDropboxRoot(path);
        var page = Page(await api.CallJsonAsync(ListFolder, JsonSerializer.Serialize(new { path = root, recursive = true, include_deleted = includeDeleted }), ct));
        while (true)
        {
            foreach (var entry in page.Entries) DropboxPaths.Relative(root, entry.Path);
            yield return page;
            if (!page.HasMore) yield break;
            page = await Continue(api, page.Cursor, ct);
        }
    }
    internal static async Task<RemotePage> Continue(DropboxApi api, string cursor, CancellationToken ct) =>
        Page(await api.CallJsonAsync(ListFolderContinue, JsonSerializer.Serialize(new { cursor }), ct));
    private static RemotePage Page(JsonElement reply) => new(reply.GetProperty(Entries).EnumerateArray().Select(v => DropboxEntries.Parse(v)).ToArray(),
        DropboxEntries.Required(reply, Cursor), reply.GetProperty(HasMore).GetBoolean());
}
