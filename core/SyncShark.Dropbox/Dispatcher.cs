using System.Net;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Submits ordered namespace commits, keeping a returned job in memory until
/// settlement.</summary>
public sealed class Dispatcher(DropboxApi scope)
{
    internal Task<IReadOnlyList<WriteResult>> Folders(IReadOnlyList<string> paths,
        CancellationToken ct) =>
        Groups(paths, CreateFolder, CreateFolderBatch, CreateFolderBatchCheck, p => p, p =>
            new { path = p, autorename = false },
            group => new { paths = group, autorename = false }, (p, m) =>
                DropboxEntries.Written(m, p, TagFolder), ct);

    internal Task<IReadOnlyList<WriteResult>> Deletes(IReadOnlyList<DeleteItem> items,
        CancellationToken ct)
    {
        static object Arg(DeleteItem item) => item.ParentRev is null ? new
        {
            path = item.Id ?? item.RemotePath
        } : new
        {
            path = item.Id ?? item.RemotePath,
            parent_rev = item.ParentRev
        };
        return Groups(items, Delete, DeleteBatch, DeleteBatchCheck, item =>
            item.RemotePath, Arg, group => new { entries = group.Select(Arg) },
            (item, m) => (item.Id != null ? DropboxEntries.Required(m, Id) == item.Id
                : PathNames.Same(DropboxEntries.Required(m, PathDisplay), item.RemotePath))
                ? new(Outcome.Done, null, null, null) : DropboxErrors.Unknown, ct,
            items.Any(item => item.Confirm != null) ? items.Single().Confirm : null);
    }

    // One function: a rename of case only takes two moves, and both count as the item's one result.
    internal async Task<IReadOnlyList<WriteResult>> Moves(IReadOnlyList<MoveItem> items,
        CancellationToken ct, bool copy = false,
        Func<CancellationToken, Task<bool>>? confirm = null)
    {
        static object Entry(MoveItem item) => new
        {
            from_path = item.Id ?? item.FromPath,
            to_path = item.DestinationNamespace + item.ToPath
        };
        object Single(MoveItem item) => copy ? new
        {
            from_path = item.Id ?? item.FromPath,
            to_path = item.DestinationNamespace + item.ToPath,
            autorename = false
        }
            : (object)new
            {
                from_path = item.Id ?? item.FromPath,
                to_path = item.DestinationNamespace + item.ToPath,
                autorename = false,
                allow_ownership_transfer = false
            };
        WriteResult Result(MoveItem item, JsonElement m)
        {
            var result = DropboxEntries.Written(m, item.ToPath);
            // The hash tells which content a copy has; text that is no hash tells nothing.
            if (copy && result.Facts is { Hash: { } hash } facts
                && !SyncShark.Dropbox.ContentHash.IsValid(hash))
                result = result with { Facts = facts with { Hash = null } };
            return item.Id != null && result.Facts != null && (result.Facts.Id == item.Id) == copy
                ? DropboxErrors.Unknown : result;
        }
        Task<IReadOnlyList<WriteResult>> Submit(IReadOnlyList<MoveItem> group) =>
            Groups(group, copy ? Copy : Move, copy ? CopyBatch : MoveBatch, copy ? CopyBatchCheck
            : MoveBatchCheck, item => item.FromPath, Single,
            rows => copy ? new { entries = rows.Select(Entry),
                autorename = false } : (object)new { entries = rows.Select(Entry),
                autorename = false, allow_ownership_transfer = false }, Result, ct,
                confirm);
        var first = items.ToArray();
        for (int i = 0; i < first.Length; i++)
            if (!copy && PathNames.CaseOnly(first[i].FromPath, first[i].ToPath))
                first[i] = first[i] with
                {
                    ToPath = PathNames.CaseRenamePath(first[i].FromPath,
                        scope.Settings.CaseRenameSuffix)
                };
        var results = (await Submit(first)).ToArray();
        var hops = Enumerable.Range(0, first.Length).Where(i =>
            first[i] != items[i] && results[i].Outcome == Outcome.Done).ToArray();
        if (hops.Length != 0)
        {
            var second = await Submit(hops.Select(i => items[i] with { FromPath = first[i].ToPath })
                .ToArray());
            for (int j = 0; j < hops.Length; j++)
                results[hops[j]] = second[j].Outcome is Outcome.Done or Outcome.Lost ? second[j]
                    : scope.Unclear(Move, second[j].Error ?? second[j].Outcome.ToString());
        }
        return results;
    }

    internal async Task<JsonElement> SettleAsync(string check, string job, CancellationToken ct,
        Action<DropboxRefusal>? refused = null)
    {
        var arg = JsonSerializer.Serialize(new
        {
            async_job_id = job
        });
        while (true)
        {
            try
            {
                var body = await scope.CallJsonAsync(check, arg, static reply =>
                    reply, ct, retryFeed: false, refused: refused);
                if (DropboxErrors.Union(body) != TagInProgress)
                    return body;
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // The refusal has set the pause Dropbox named. A pause for writes alone does not
                // hold back a read such as this question, so it is waited for here.
                await scope.Limiter.WaitAsync(scope.Namespace, true, ct);
            }
        }
    }

    // One function: every part, also a halved one, adds its answers to one list in the items' order.
    private async Task<IReadOnlyList<WriteResult>> Groups<T>(IReadOnlyList<T> items, string single,
        string batch, string check,
        Func<T, string> path, Func<T, object> one, Func<T[], object> many,
            Func<T, JsonElement, WriteResult> success, CancellationToken ct,
        Func<CancellationToken, Task<bool>>? confirm = null)
    {
        var all = new List<WriteResult>(items.Count);
        foreach (var chunk in items.Chunk(Routes.MaxEntries(batch)))
            await Submit(chunk);
        return all;

        // One submission: the gate is held until the job has settled, and each answer maps to its rows.
        async Task Submit(T[] rows)
        {
            bool solo = rows.Length == 1;
            var step = solo ? single : batch;
            (IReadOnlyList<WriteResult>? Rows, WriteResult? Failure) result;
            try
            {
                result = await scope.CommitAsync(async token =>
                {
                    var (body, failure) = await scope.WriteAsync(step,
                        JsonSerializer.Serialize(solo ? one(rows[0]) : many(rows)), null, token,
                        itemPath: solo ? path(rows[0]) : null, confirm: confirm);
                    if (failure != null)
                        return (Rows: (IReadOnlyList<WriteResult>?)null, Failure: failure);
                    try
                    {
                        if (solo)
                            return (Rows: scope.Confirmed(step, body, [success(rows[0],
                                body.GetProperty(Metadata))]), Failure: (WriteResult?)null);
                        if (DropboxErrors.Union(body) == AsyncJobId)
                        {
                            step = check;
                            body = await SettleAsync(check,
                                DropboxEntries.Required(body, AsyncJobId), token);
                        }
                        return (Rows: scope.Confirmed(step, body, DropboxReplyShapes.Batch(batch,
                            body, rows.Length, (i, m) => success(rows[i], m))),
                            Failure: (WriteResult?)null);
                    }
                    catch (OperationCanceledException e) when (token.IsCancellationRequested)
                    {
                        return (Rows: (IReadOnlyList<WriteResult>?)null,
                            Failure: scope.Unclear(step, DropboxErrors.Answer(e)));
                    }
                    catch (Exception e) when (!token.IsCancellationRequested
                        && e is IOException or InvalidDataException or JsonException
                        or KeyNotFoundException or InvalidOperationException or FormatException
                        or HttpRequestException)
                    {
                        return (Rows: (IReadOnlyList<WriteResult>?)null,
                            Failure: scope.Unclear(step, DropboxErrors.Answer(e)));
                    }
                }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                result = (null, WriteResult.Cancelled);
            }
            if (!solo && result.Failure?.Error == nameof(TextKey.FailDropboxTooManyFiles))
            {
                var middle = rows.Length / 2;
                await Submit(rows[..middle]);
                await Submit(rows[middle..]);
            }
            else
                all.AddRange(result.Rows ?? Enumerable.Repeat(result.Failure!, rows.Length));
        }
    }
}
