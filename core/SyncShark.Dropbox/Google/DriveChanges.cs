using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using static SyncShark.Google.DriveApi;

namespace SyncShark.Google;

// Only complete parent listings can establish membership or the absence of a name.
internal sealed class DriveChanges(DriveApi api, PairDef pair, Func<CancellationToken, Task<string>> open,
    int batch, Func<string, string[], string[], CancellationToken, Task<IReadOnlyList<ItemRow>>> readRows)
{
    private static readonly string[] ModifiedFormats = ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK"];
    private readonly string prefix = pair.ConnectionId + ":";
    // An unread row with this in place of its revision waits for a change of the item: Drive answered, and there is nothing to sync.
    private const string Unsupported = nameof(TextKey.FailDriveUnsupported);
    private readonly IReadOnlyList<IgnoreRule> ignores = [.. pair.Rules.Ignores, IgnoreRule.Reserved];

    private RemoteFacts Facts(string parent, (string Id, string Name, string Type, string? Version,
        string? Head, string? Size, string? Modified, string? Hash, bool Closed) item)
    {
        var id = prefix + item.Id;
        // Drive lists nothing in a folder that is closed to the user. A missing answer closes none.
        if (item.Type == Route("folderType")) return new(true, id, null, null, item.Closed ? -1 : 0, 0);
        var hash = item.Hash is { Length: SHA256.HashSizeInBytes * 2 } listed && listed.All(Uri.IsHexDigit) ? listed : null;
        var typed = !string.IsNullOrWhiteSpace(item.Type);
        if (typed && (hash == null || item.Type.StartsWith(Route("workspacePrefix"), StringComparison.Ordinal))) return new(false, id, Unsupported, null, -1, 0);
        if (!typed || hash == null ||
            !long.TryParse(item.Version, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !long.TryParse(item.Size, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            item.Head is "" || item.Modified == null || !(item.Modified.EndsWith('Z') || item.Modified.AsSpan().LastIndexOfAny('+', '-') > item.Modified.IndexOf('T')) ||
            !DateTimeOffset.TryParseExact(item.Modified, ModifiedFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var modified)) return new(false, id, null, null, -1, 0);
        var rev = JsonSerializer.Serialize(new[] { pair.ConnectionId, pair.RemoteRootId, item.Id, parent, item.Version, item.Head });
        return new(false, id, rev, hash.ToLowerInvariant(), size, TimeRules.Seconds(modified));
    }

    private async Task<List<RemoteSeen>> Children(string access, string parent, string path, CancellationToken ct)
    {
        var items = new Dictionary<string, (string Name, RemoteFacts Facts)>(StringComparer.Ordinal);
        await api.ListParentAsync(access, parent, item =>
        {
            var value = (item.Name, Facts(parent, item));
            if (!items.TryAdd(item.Id, value) && items[item.Id] != value) throw Incomplete();
            return Task.CompletedTask;
        }, items.Clear, ct);
        var rows = new List<RemoteSeen>(items.Count);
        foreach (var group in items.GroupBy(i => RelativePaths.StoredPart(i.Value.Name, i.Key), PathNames.Comparer))
        {
            ct.ThrowIfCancellationRequested();
            var facts = group.First().Value.Facts;
            if (group.All(i => IgnoreRule.IsIgnored(i.Value.Name, i.Value.Facts.IsFolder, ignores))) continue;
            if (!group.Skip(1).Any())
            {
                rows.Add(new(PathNames.RootedDropboxPath(path, group.Key), facts));
                continue;
            }
            // Select a stable representative independently of the service's page order.
            var leader = group.MinBy(i => i.Key, StringComparer.Ordinal);
            var held = RelativePaths.RefusedSpelling(leader.Value.Name, leader.Key);
            rows.Add(new(PathNames.RootedDropboxPath(path, RelativePaths.StoredPart(leader.Value.Name, leader.Key)), new(group.Any(i => i.Value.Facts.IsFolder), held, null, null, -1, 0)));
            foreach (var (id, item) in group)
                rows.Add(new(PathNames.RootedDropboxPath(path, RelativePaths.RefusedSpelling(item.Name, id)),
                    new(item.Facts.IsFolder, item.Facts.Id, null, null, RemoteFacts.NonDownloadable, 0)));
        }
        return rows;
    }

    internal async Task<RemoteSeen> Resolve(string path, CancellationToken ct)
    {
        var root = await api.ResolveAsync(await open(ct), pair.RemoteRootId!, ct);
        var at = new RemoteSeen("", new(true, prefix + root, null, null, 0, 0));
        if (path is "" or "/") return at;
        var relative = PathNames.NormalizeInventoryPath(PathNames.RelativeUnderDropboxRoot("", path) ?? throw Incomplete());
        var keys = PathNames.Ancestors(relative).Reverse().Append(relative).Select(PathNames.Key).ToArray();
        var known = (await readRows(pair.Id, [], keys, ct)).Where(r => r.Remote != null).ToDictionary(r => r.Key);
        var index = 0;
        foreach (var part in relative.Split('/'))
        {
            if (at.Facts is not { IsFolder: true, Size: >= 0 } folder) throw Incomplete();
            known.TryGetValue(keys[index++], out var saved);
            var children = await Children(await open(ct), folder.Id[prefix.Length..], at.Path, ct);
            var child = children.SingleOrDefault(row => PathNames.Same(PathNames.Name(row.Path), part));
            if (child?.Facts is { Size: < 0 } unread) return new(path, unread with { Size = -1 });
            // An unread item that is not at its place any more is held there while it waits elsewhere. One parent cannot tell; the pair's whole listing can.
            if (saved?.Remote is { Size: -1 } held && child?.Facts?.Id != held.Id) return new(path, held);
            // The old occupant is still listed, under a different name.
            if (saved?.Remote is { } previous && child?.Facts?.Id != previous.Id && children.Any(row => row.Facts?.Id == previous.Id))
                throw Incomplete();
            if (child == null) return new(path, null);
            at = child;
        }
        return at;
    }

    private async Task<JsonDocument> Changes(string cursor, CancellationToken ct)
    {
        var url = $"{Route("changes")}?includeRemoved=true&pageToken={Uri.EscapeDataString(cursor)}&fields=nextPageToken,newStartPageToken,changes(fileId)";
        var access = await open(ct);
        try { return await api.SendAsync(url, access, ct); }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Gone or HttpStatusCode.Unauthorized)
        {
            var cause = e.StatusCode == HttpStatusCode.Unauthorized ? TextKey.GoogleReconnect : TextKey.FolderListIncomplete;
            throw new RemoteReadStoppedException(cause, Text.Get(cause));
        }
    }

    // Empty intermediate pages prove nothing. Only the observer saves the terminal position.
    internal async Task<string?> QuietPosition(string cursor, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { cursor };
        while (true)
        {
            using var page = await Changes(cursor, ct);
            ct.ThrowIfCancellationRequested();
            var root = page.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("changes", out var entries) ||
                entries.ValueKind != JsonValueKind.Array) throw Incomplete();
            var more = root.TryGetProperty("nextPageToken", out _);
            if (more == root.TryGetProperty("newStartPageToken", out _)) throw Incomplete();
            var next = Value(root, more ? "nextPageToken" : "newStartPageToken");
            if (string.IsNullOrWhiteSpace(next) || more && !seen.Add(next)) throw Incomplete();
            if (entries.GetArrayLength() != 0) return null;
            if (!more) return next;
            cursor = next;
        }
    }

    internal async IAsyncEnumerable<RemotePage> Inventory(string path, bool recursive, [EnumeratorCancellation] CancellationToken ct)
    {
        var root = await Resolve(path, ct);
        if (root.Facts is not { IsFolder: true, Size: >= 0 }) throw Incomplete();
        var cursor = "";
        if (recursive)
        {
            using var token = await api.SendAsync(Route("startPageToken"), await open(ct), ct);
            cursor = Required(token.RootElement, "startPageToken");
        }
        var rows = new List<RemoteSeen>();
        var holds = new Dictionary<string, RemoteSeen>(PathNames.Comparer);
        await foreach (var row in Walk(root, recursive, ct))
        {
            rows.Add(row);
            if (rows.Count < batch) continue;
            if (recursive) await Protect(rows, holds, ct);
            yield return new(rows, "", true);
            rows = [];
        }
        if (recursive) await Protect(rows, holds, ct);
        foreach (var old in holds.Values)
        {
            if (rows.Count == batch)
            {
                yield return new(rows, "", true);
                rows = [];
            }
            rows.Add(old);
        }
        ct.ThrowIfCancellationRequested();
        yield return new(rows, cursor, false);
    }

    private async Task Protect(List<RemoteSeen> rows, Dictionary<string, RemoteSeen> holds, CancellationToken ct)
    {
        // One item can be listed at two places when it moves during the walk; both stand.
        var uncertain = rows.Where(r => r.Facts is { Size: < 0 } f && f.Id.StartsWith(prefix, StringComparison.Ordinal))
            .ToLookup(r => r.Facts!.Id, StringComparer.Ordinal);
        if (uncertain.Count == 0) return;
        foreach (var old in await readRows(pair.Id, [.. uncertain.Select(g => g.Key)], [], ct))
        {
            var id = old.Base?.RemoteId;
            if (id == null || !uncertain.Contains(id)) id = old.Remote?.Id;
            if (id == null || !uncertain.Contains(id) || old.Remote?.Size == RemoteFacts.NonDownloadable) continue;
            // What never synced and could not be given has nothing to protect at its old place, unless a PC item stands there.
            if (old is { Base: null, Local: null, Remote.Rev: Unsupported }) continue;
            var path = PathNames.RootedDropboxPath(pair.RemoteRoot, old.Path);
            if (uncertain[id].Any(r => PathNames.Same(path, Place(r)))) continue;
            var item = uncertain[id].First();
            var held = item.Facts!.Size == RemoteFacts.NonDownloadable ? PathNames.Name(item.Path) : id;
            holds.TryAdd(path, new(path, new(old.Base?.IsFolder ?? item.Facts.IsFolder, held, item.Facts.Rev, null, -1, 0)));
        }

        static string Place(RemoteSeen row) => row.Facts!.Size != RemoteFacts.NonDownloadable ? row.Path :
            PathNames.RootedDropboxPath(PathNames.Parent(row.Path), RelativePaths.RealName(PathNames.Name(row.Path)));
    }

    private async IAsyncEnumerable<RemoteSeen> Walk(RemoteSeen root, bool recursive,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var pending = new Stack<(RemoteSeen Folder, bool Leaving)>();
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        pending.Push((root, false));
        while (pending.TryPop(out var step))
        {
            var folder = step.Folder;
            var id = folder.Facts!.Id;
            if (step.Leaving)
            {
                ancestors.Remove(id);
                continue;
            }
            if (!ancestors.Add(id)) throw Incomplete();
            pending.Push((folder, true));
            var access = await open(ct);
            List<RemoteSeen>? children = null;
            try { children = await Children(access, id[prefix.Length..], folder.Path, ct); }
            catch (Exception error) when (folder != root && (error is InvalidDataException or InventoryIncompleteException ||
                error is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.OK }))
            {
                // A failed parent proves nothing about its old children. Stage its unread marker instead.
            }
            if (folder != root) yield return children == null ? folder with { Facts = folder.Facts! with { Size = -1 } } : folder;
            if (children == null) continue;
            foreach (var row in children)
            {
                if (recursive && row.Facts is { IsFolder: true, Size: >= 0 }) pending.Push((row, false));
                else yield return row;
            }
        }
    }
}
