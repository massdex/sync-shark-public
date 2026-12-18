using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Submits ordered namespace commits, keeping a returned job in memory until settlement.</summary>
public sealed class Dispatcher(DropboxApi scope)
{
    internal Task<IReadOnlyList<WriteResult>> Folders(IReadOnlyList<string> paths, CancellationToken ct) =>
        Groups(paths, CreateFolder, CreateFolderBatch, CreateFolderBatchCheck, p => p, p => new { path = p, autorename = false },
            group => new { paths = group, autorename = false }, (p, m) => DropboxEntries.Written(m, p, TagFolder), ct);

    internal Task<IReadOnlyList<WriteResult>> Deletes(IReadOnlyList<DeleteItem> items, CancellationToken ct)
    {
        static object Arg(DeleteItem item) => item.ParentRev is null ? new { path = item.Id ?? item.RemotePath } : new { path = item.Id ?? item.RemotePath, parent_rev = item.ParentRev };
        return Groups(items, Delete, DeleteBatch, DeleteBatchCheck, item=>item.RemotePath, Arg, group => new { entries = group.Select(Arg) },
            (item, m) => (item.Id!=null ? DropboxEntries.Required(m,Id)==item.Id : PathNames.Same(DropboxEntries.Required(m, PathDisplay), item.RemotePath)) ? new(Outcome.Done, null, null, null) : DropboxErrors.Unknown, ct);
    }

    internal async Task<IReadOnlyList<WriteResult>> Moves(IReadOnlyList<MoveItem> items, CancellationToken ct, bool copy=false)
    {
        static object Entry(MoveItem item) => new { from_path = item.Id ?? item.FromPath, to_path = item.DestinationNamespace + item.ToPath };
        object Single(MoveItem item) => copy ? new {from_path=item.Id ?? item.FromPath,to_path=item.DestinationNamespace+item.ToPath,autorename=false}
            : (object)new {from_path=item.Id ?? item.FromPath,to_path=item.DestinationNamespace+item.ToPath,autorename=false,allow_ownership_transfer=false};
        WriteResult Result(MoveItem item,JsonElement m) {
            var result=DropboxEntries.Written(m,item.ToPath);
            return item.Id!=null && result.Facts!=null && (result.Facts.Id==item.Id)==copy ? DropboxErrors.Unknown : result;
        }
        Task<IReadOnlyList<WriteResult>> Submit(IReadOnlyList<MoveItem> group) => Groups(group, copy?Copy:Move, copy?CopyBatch:MoveBatch, copy?CopyBatchCheck:MoveBatchCheck, item=>item.FromPath, Single,
            rows => copy ? new {entries=rows.Select(Entry),autorename=false} : (object)new { entries=rows.Select(Entry),autorename=false,allow_ownership_transfer=false }, Result, ct);
        var first = items.ToArray();
        for (int i = 0; i < first.Length; i++) if (!copy && PathNames.CaseOnly(first[i].FromPath, first[i].ToPath))
            first[i] = first[i] with { ToPath = PathNames.CaseRenamePath(first[i].FromPath, scope.Settings.CaseRenameSuffix) };
        var results = (await Submit(first)).ToArray();
        var hops = Enumerable.Range(0, first.Length).Where(i => first[i] != items[i] && results[i].Outcome == Outcome.Done).ToArray();
        if (hops.Length != 0)
        {
            var second = await Submit(hops.Select(i => items[i] with { FromPath=first[i].ToPath }).ToArray());
            for (int j = 0; j < hops.Length; j++) results[hops[j]] = second[j].Outcome == Outcome.Done ? second[j] : DropboxErrors.Unknown;
        }
        return results;
    }

    internal async Task<JsonElement> SettleAsync(string check, string job, CancellationToken ct, Action<object>? refused = null)
    {
        var arg = JsonSerializer.Serialize(new { async_job_id = job });
        JsonElement body;
        do { body = await scope.CallJsonAsync(check, arg, static reply => reply, ct, retryFeed:false, refused:refused); }
        while (DropboxErrors.Union(body) == TagInProgress);
        return body;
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
            (IReadOnlyList<WriteResult>? Rows,WriteResult? Failure) result;
            try {result = await scope.CommitAsync(async token => {
                var (body, failure) = await scope.WriteAsync(solo ? single : batch, JsonSerializer.Serialize(solo ? one(rows[0]) : many(rows)), null, token,itemPath:solo?path(rows[0]):null);
                if (failure != null) return (Rows: (IReadOnlyList<WriteResult>?)null, Failure: failure);
                try {
                    if (solo) return (Rows: (IReadOnlyList<WriteResult>)[success(rows[0], body.GetProperty(Metadata))], Failure: (WriteResult?)null);
                    if (DropboxErrors.Union(body) == AsyncJobId)
                        body = await SettleAsync(check, DropboxEntries.Required(body, AsyncJobId), token);
                    return (Rows: DropboxReplyShapes.Batch(batch, body, rows.Length, (i, m) => success(rows[i], m)), Failure: (WriteResult?)null);
                } catch (OperationCanceledException) when(token.IsCancellationRequested){return (Rows:(IReadOnlyList<WriteResult>?)null,Failure:DropboxErrors.Unknown);}
                catch (Exception e) when (!token.IsCancellationRequested && e is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or HttpRequestException)
                { return (Rows: (IReadOnlyList<WriteResult>?)null, Failure: DropboxErrors.Unknown); }
            }, ct);}catch(OperationCanceledException) when(ct.IsCancellationRequested){result=(null,WriteResult.Cancelled);}
            if (!solo && result.Failure?.Error == nameof(TextKey.FailDropboxTooManyFiles))
            {
                var middle = rows.Length / 2;
                await Submit(rows[..middle]); await Submit(rows[middle..]);
            }
            else all.AddRange(result.Rows ?? Enumerable.Repeat(result.Failure!, rows.Length));
        }
    }
}
