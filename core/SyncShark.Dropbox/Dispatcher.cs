using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Submits ordered namespace commits, keeping a returned job in memory until settlement.</summary>
public sealed class Dispatcher(DropboxApi scope)
{
    private static readonly string CaseSuffix = SettingsParser.Load().CaseRenameSuffix;
    internal Task<IReadOnlyList<WriteResult>> Folders(IReadOnlyList<string> paths, CancellationToken ct) =>
        Groups(paths, CreateFolder, CreateFolderBatch, CreateFolderBatchCheck, p => p, p => new { path = p, autorename = false },
            group => new { paths = group, autorename = false }, (p, m) => DropboxEntries.Written(m, p, TagFolder), ct);

    internal Task<IReadOnlyList<WriteResult>> Deletes(IReadOnlyList<DeleteItem> items, CancellationToken ct)
    {
        static object Arg(DeleteItem item) => item.ParentRev is null ? new { path = item.RemotePath } : new { path = item.RemotePath, parent_rev = item.ParentRev };
        return Groups(items, Delete, DeleteBatch, DeleteBatchCheck, item=>item.RemotePath, Arg, group => new { entries = group.Select(Arg) },
            (item, m) => PathNames.Same(DropboxEntries.Required(m, PathDisplay), item.RemotePath) ? new(Outcome.Done, null, null, null) : DropboxErrors.Unknown, ct);
    }

    internal async Task<IReadOnlyList<WriteResult>> Moves(IReadOnlyList<MoveItem> items, CancellationToken ct)
    {
        static object Arg(MoveItem item) => new { from_path = item.FromPath, to_path = item.ToPath };
        Task<IReadOnlyList<WriteResult>> Submit(IReadOnlyList<MoveItem> group) => Groups(group, Move, MoveBatch, MoveBatchCheck, item=>item.FromPath, Arg,
            rows => new { entries = rows.Select(Arg), autorename = false }, (item, m) => DropboxEntries.Written(m, item.ToPath), ct);
        var first = items.ToArray();
        for (int i = 0; i < first.Length; i++) if (PathNames.CaseOnly(first[i].FromPath, first[i].ToPath))
            first[i] = first[i] with { ToPath = PathNames.CaseRenamePath(first[i].FromPath, CaseSuffix) };
        var results = (await Submit(first)).ToArray();
        var hops = Enumerable.Range(0, first.Length).Where(i => first[i] != items[i] && results[i].Outcome == Outcome.Done).ToArray();
        if (hops.Length != 0)
        {
            var second = await Submit(hops.Select(i => new MoveItem(first[i].ToPath, items[i].ToPath)).ToArray());
            for (int j = 0; j < hops.Length; j++) results[hops[j]] = second[j].Outcome == Outcome.Done ? second[j] : DropboxErrors.Unknown;
        }
        return results;
    }

    private async Task<IReadOnlyList<WriteResult>> Groups<T>(IReadOnlyList<T> items, string single, string batch, string check,
        Func<T,string> path, Func<T, object> one, Func<T[], object> many, Func<T, JsonElement, WriteResult> success, CancellationToken ct)
    {
        var all = new List<WriteResult>(items.Count);
        foreach (var chunk in items.Chunk(Routes.MaxEntries(batch))) await Submit(chunk);
        return all;

        async Task Submit(T[] rows)
        {
            bool solo = rows.Length == 1;
            var result = await scope.CommitAsync(async token => {
                var (body, failure) = await scope.WriteAsync(solo ? single : batch, JsonSerializer.Serialize(solo ? one(rows[0]) : many(rows)), null, token,itemPath:solo?path(rows[0]):null);
                if (failure != null) return (Rows: (IReadOnlyList<WriteResult>?)null, Failure: failure);
                try {
                    if (solo) return (Rows: (IReadOnlyList<WriteResult>)[success(rows[0], body.GetProperty(Metadata))], Failure: (WriteResult?)null);
                    if (DropboxErrors.Union(body) == AsyncJobId)
                    {
                        var arg = JsonSerializer.Serialize(new { async_job_id = DropboxEntries.Required(body, AsyncJobId) });
                        do { body = await scope.CallJsonAsync(check, arg, token); } while (DropboxErrors.Union(body) == TagInProgress);
                    }
                    return (Rows: DropboxReplyShapes.Batch(batch, body, rows.Length, (i, m) => success(rows[i], m)), Failure: (WriteResult?)null);
                } catch (Exception e) when (!token.IsCancellationRequested && e is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or HttpRequestException)
                { return (Rows: (IReadOnlyList<WriteResult>?)null, Failure: DropboxErrors.Unknown); }
            }, ct);
            if (!solo && result.Failure?.Error == nameof(TextKey.FailDropboxTooManyFiles))
            {
                var middle = rows.Length / 2;
                await Submit(rows[..middle]); await Submit(rows[middle..]);
            }
            else all.AddRange(result.Rows ?? Enumerable.Repeat(result.Failure!, rows.Length));
        }
    }
}
