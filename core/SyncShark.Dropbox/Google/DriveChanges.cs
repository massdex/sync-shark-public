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
    private readonly IReadOnlyList<IgnoreRule> ignores = [.. pair.Rules.Ignores, IgnoreRule.Reserved];

    private RemoteFacts Facts(string parent, (string Id, string Name, string Type, string? Version,
        string? Head, string? Size, string? Modified, string? Hash) item)
    {
        var id = prefix + item.Id;
        if (item.Type == Route("folderType")) return new(true, id, null, null, 0, 0);
        if (string.IsNullOrWhiteSpace(item.Type) || item.Type.StartsWith(Route("workspacePrefix"), StringComparison.Ordinal) ||
            !long.TryParse(item.Version, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !long.TryParse(item.Size, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            item.Hash is not { Length: SHA256.HashSizeInBytes * 2 } hash || !hash.All(Uri.IsHexDigit) ||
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
            if (saved?.Remote is { Size: -1 } held && RelativePaths.IsRespelled(held.Id)) return new(path, held);
            var children = await Children(await open(ct), folder.Id[prefix.Length..], at.Path, ct);
            var child = children.SingleOrDefault(row => PathNames.Same(PathNames.Name(row.Path), part));
            if (child?.Facts is { Size: < 0 } unread) return new(path, unread with { Size = -1 });
            // An unread sibling could be the old occupant under a different name.
            if (saved?.Remote is { } previous && child?.Facts?.Id != previous.Id && children.Any(row => row.Facts?.Size == -1))
                throw Incomplete();
            if (child == null) return new(path, null);
            at = child;
        }
        return at;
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
        var uncertain = new Dictionary<string, RemoteSeen>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row.Facts is { Size: < 0 } f && f.Id.StartsWith(prefix, StringComparison.Ordinal) && !uncertain.TryAdd(f.Id, row))
                throw Incomplete();
        if (uncertain.Count == 0) return;
        foreach (var old in await readRows(pair.Id, [.. uncertain.Keys], [], ct))
        {
            var id = old.Base?.RemoteId;
            if (id == null || !uncertain.ContainsKey(id)) id = old.Remote?.Id;
            if (id == null || !uncertain.TryGetValue(id, out var item) || old.Remote?.Size == RemoteFacts.NonDownloadable) continue;
            var path = PathNames.RootedDropboxPath(pair.RemoteRoot, old.Path);
            var name = PathNames.Name(item.Path);
            if (item.Facts!.Size == RemoteFacts.NonDownloadable)
            {
                var real = PathNames.RootedDropboxPath(PathNames.Parent(item.Path), RelativePaths.RealName(name));
                if (PathNames.Same(path, real)) continue;
            }
            else if (PathNames.Same(path, item.Path)) continue;
            var held = item.Facts.Size == RemoteFacts.NonDownloadable ? name : id;
            holds.TryAdd(path, new(path, new(old.Base?.IsFolder ?? item.Facts.IsFolder, held, null, null, -1, 0)));
        }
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
