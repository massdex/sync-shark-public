using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Searches an account and reads its thumbnails.</summary>
internal static class AccountBrowser
{
    internal static async IAsyncEnumerable<RemotePage> Search(DropboxApi scope, string path,
        string query, [EnumeratorCancellation] CancellationToken ct)
    {
        var options = new Dictionary<string, object> { { DropboxProtocol.SearchFileStatus,
            DropboxProtocol.SearchActiveFiles }, { DropboxProtocol.SearchNamesOnly, false },
            { DropboxProtocol.SearchMaximumResults, Routes.MaxEntries(DropboxProtocol.Search) } };
        if (path.Length > 0)
            options.Add(DropboxProtocol.Path, path);
        var result = await scope.CallJsonAsync(DropboxProtocol.Search, JsonSerializer.Serialize(new
        {
            query,
            options
        }), ct);
        while (true)
        {
            var entries = result.GetProperty(DropboxProtocol.SearchMatches).EnumerateArray().Select(
                m => DropboxEntries.Parse(m.GetProperty(DropboxProtocol.Metadata)
                .GetProperty(DropboxProtocol.Metadata))).ToArray();
            foreach (var entry in entries)
                DropboxPaths.RequireUnder("", entry.Path);
            bool more = result.GetProperty(DropboxProtocol.HasMore).GetBoolean();
            string cursor = more ? DropboxEntries.Required(result,
                DropboxProtocol.Cursor) : string.Empty;
            yield return new(entries, cursor, more);
            if (!more)
                yield break;
            result = await scope.CallJsonAsync(DropboxProtocol.SearchContinue,
                JsonSerializer.Serialize(new
            {
                cursor
            }), ct);
        }
    }
    internal static async Task<string?[]> Thumbnails(DropboxApi scope, string[] paths, string size,
        CancellationToken ct)
    {
        var images = new string?[paths.Length];
        foreach (var indexes in Enumerable.Range(0, paths.Length)
            .Where(i => FileThumbnail.CanRead(paths[i]))
            .Chunk(Routes.MaxEntries(DropboxProtocol.Thumbnails)))
        {
            var entries = indexes.Select(i =>
                new { path = paths[i], format = DropboxProtocol.ThumbnailFormat, size,
                mode = DropboxProtocol.ThumbnailFit });
            var result = await scope.CallJsonAsync(DropboxProtocol.Thumbnails,
                JsonSerializer.Serialize(new
            {
                entries
            }), ct);
            var replies = result.GetProperty(DropboxProtocol.Entries);
            if (replies.GetArrayLength() != indexes.Length)
                throw new InvalidDataException();
            for (int i = 0; i < indexes.Length; i++)
                if (replies[i].GetProperty(DropboxProtocol.Tag)
                    .GetString() == DropboxProtocol.TagSuccess)
                    images[indexes[i]] = replies[i].GetProperty(
                        DropboxProtocol.ThumbnailData).GetString();
        }
        return images;
    }
}
