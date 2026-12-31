using System.Buffers;
using System.Globalization;
using System.Net;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Streams bytes into upload sessions and commits them conditionally, one alone or a group
/// together.</summary>
internal static class UploadContent
{
    internal sealed record Stage(object Cursor, object Commit, string Digest);
    // Joining costs two requests beside the save, so it saves requests from three files on.
    private const int FewestJoined = 3;
    private static object Commit(UploadItem item, DropboxApi api) => new
    {
        path = item.RemotePath,
        mode = item.IfRev == null ? (object)"add"
            : new Dictionary<string, string> { [Tag] = "update", ["update"] = item.IfRev },
        autorename = false,
        strict_conflict = true,
        client_modified = SentTime(new(item.Source.MtimeTicks, TimeSpan.Zero), api)
            .ToString(ClientModifiedFormat, CultureInfo.InvariantCulture)
    };
    // A time that is unset or later than now was not set by this device's clock as it is now, so the
    // clock's difference says nothing about it.
    private static DateTimeOffset SentTime(DateTimeOffset modified, DropboxApi api) =>
        TimeRules.Unreliable(modified, api.Clock.GetUtcNow()) ? modified
            : modified + (api.ServerClock.Offset?.Offset ?? TimeSpan.Zero);
    private static WriteResult Unread =>
        DropboxErrors.Failure(Outcome.Permanent, TextKey.FailLocalUnreadable);

    // One upload owns stream, session offsets and per-entry completion from start to finish.
    internal static async Task<IReadOnlyList<WriteResult>> Send(DropboxApi api,
        IReadOnlyList<UploadItem> items, CancellationToken ct)
    {
        var results = new WriteResult[items.Count];
        foreach (var indexes in Enumerable.Range(0, items.Count)
            .Chunk(Routes.MaxEntries(UploadSessionFinishBatch)))
        {
            // One read takes such a file whole.
            SortedSet<int> small = [.. indexes.Where(i => items[i] is
                { Together: true, Source.Size: > 0 } item
                && item.Source.Size <= api.Settings.StreamCopyBufferBytes)];
            if (small.Count < FewestJoined)
                small.Clear();
            var joined = JoinedUpload.Send(api, items, small, results, ct);
            async Task<Stage?> Joined(int i) => (await joined).GetValueOrDefault(i);
            var files = indexes.Select(i =>
            {
                var broken = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                return (Index: i, Broken: broken.Task,
                    Staged: small.Contains(i) ? Joined(i)
                        : StageItem(api, items, i, results, broken, ct));
            }).ToArray();
            await Task.WhenAll(files.Select(f => Task.WhenAny(f.Staged, f.Broken)));
            // Files that wait to send a part again do not hold up the others: each has its own
            // commit.
            var ready = files.ToLookup(f => f.Staged.IsCompleted, f => (f.Index, f.Staged));
            await Task.WhenAll([Commit([.. ready[true]]),
                .. ready[false].Select(file => Commit([file]))]);
        }
        return results;

        async Task Commit((int Index, Task<Stage?> Staged)[] group)
        {
            var staged = await Task.WhenAll(group.Select(f => f.Staged));
            var pending = group.Select(f => f.Index).Zip(staged).Where(p => p.Second != null)
                .ToArray();
            if (pending.Length == 0)
                return;
            var one = pending.Length == 1 ? Sending(items, pending[0].First) : null;
            using var finishing = PairActivitySlot.Show(one == null
                ? new(PairActivityKind.FinishUpload, WriteSide: Side.Remote,
                    ItemCount: pending.Length)
                : one with { Kind = PairActivityKind.FinishUpload, BytesDone = one.BytesTotal });
            WriteResult[] finished;
            try
            {
                finished = await Finish(api, items, pending, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                finished = Enumerable.Repeat(WriteResult.Cancelled, pending.Length).ToArray();
            }
            for (int j = 0; j < pending.Length; j++)
                results[pending[j].First] = finished[j];
        }
    }
    private static PairActivityInfo Sending(IReadOnlyList<UploadItem> items, int i)
    {
        var item = items[i];
        long? total = item.Source.Size > 0 ? item.Source.Size : null;
        return new(PairActivityKind.Upload, Side.Local, Side.Remote, item.LocalRelativePath,
            item.RemoteRelativePath, null, i + 1, total == null ? null : 0, total)
        {
            Reason = Text.Get(item.IfRev == null ? TextKey.ReasonAddRemote
                : TextKey.ReasonUpdateRemote)
        };
    }
    /// <summary>Checks one source and starts its row; the answer says why it cannot be sent.</summary>
    internal static WriteResult? Begin(UploadItem item)
    {
        if (item.Source.Size < 0 || item.Source.IsFolder || !item.Content.CanRead ||
            (item.Content.CanSeek && (item.Content.Position != 0
                || item.Content.Length != item.Source.Size)))
            return Unread;
        item.File?.Start(Op.Upload, item.RemoteRelativePath!, total: item.Source.Size);
        return null;
    }
    /// <summary>What the save needs of a file whose bytes are all in this session.</summary>
    internal static Stage Staged(DropboxApi api, UploadItem item, string session, string digest) =>
        new(new
        {
            session_id = session,
            offset = item.Source.Size
        }, Commit(item, api), digest);
    private static async Task<Stage?> StageItem(DropboxApi api, IReadOnlyList<UploadItem> items,
        int i, WriteResult[] results, TaskCompletionSource broken, CancellationToken ct)
    {
        try
        {
            var item = items[i];
            if (Begin(item) is { } unread)
            {
                results[i] = unread;
                return null;
            }
            using var activity = PairActivitySlot.Show(Sending(items, i));
            using var hash = new ContentHash();
            var (session, failure) = await SendParts(api, item, hash, activity, broken, ct);
            if (failure != null)
            {
                results[i] = failure;
                return null;
            }
            api.Limiter.Transfers.Finished(true);
            return Staged(api, item, session!, hash.Finish());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            results[i] = WriteResult.Cancelled;
            return null;
        }
        finally
        {
            items[i].Content.Dispose();
        }
    }

    // One function: one loop owns the offset, the session and the count of failures.
    // Sends every byte into one session. After a broken part it goes on from what Dropbox has, as
    // long as the waits between two tries still grow; after that the engine takes the item up later
    // as a whole.
    private static async Task<(string? Session, WriteResult? Failure)> SendParts(DropboxApi api,
        UploadItem item, ContentHash hash, PairActivitySlot.OperationScope? activity,
        TaskCompletionSource broken, CancellationToken ct)
    {
        var path = item.RemoteRelativePath ?? item.RemotePath;
        long size = item.Source.Size, offset = 0;
        string? session = null;
        int failures = 0;
        do
        {
            long length = Math.Min(size - offset, Routes.ContentRequestBytes);
            bool close = offset + length == size;
            using var body = new Body(item.Content, length, close, hash, activity, offset,
                api.Settings.StreamCopyBufferBytes, item.File);
            DropboxRefusal? refusal = null;
            var (reply, failure) = await api.WriteAsync(session == null ? UploadSessionStart
                : UploadSessionAppend, PartArgument(session, offset, close), body, ct,
                itemPath: path, refused: answer => refusal = answer);
            if ((body.Failure ?? failure) is { } error)
            {
                long has = session == null || body.Failure != null ? offset
                    : Confirmed(refusal, offset, hash.TotalBytes, size);
                failures = has > offset ? 0 : failures + 1;
                bool goesOn = has > offset || session != null && body.Failure == null
                    && error.Outcome is Outcome.Transient or Outcome.Lost
                    && StillGrows(api.Settings.Backoff, failures);
                if (!goesOn || has < size && !CanReadAgain(item))
                    return (null, error.Outcome == Outcome.Lost ? error with
                    {
                        Outcome = Outcome.Transient
                    } : error);
                if (failures > 0)
                {
                    broken.TrySetResult();
                    await api.Limiter.WaitForRetryAsync(failures, error.Wait, ct,
                        limited: error.Wait != null, itemPath: path, sends: true);
                }
                offset = has;
                if (offset < size)
                    item.Content.Position = offset;
                continue;
            }
            if (session == null && (session =
                StringValue(DropboxErrors.Field(reply, SessionId))) is null or "")
                return (null, DropboxErrors.Failure(Outcome.Transient, TextKey.DropboxRefused));
            offset += length;
            failures = 0;
        } while (offset < size);
        return (session, null);
    }

    private static string PartArgument(string? session, long offset, bool close) =>
        JsonSerializer.Serialize<object>(session == null ? new
        {
            close
        } : new
        {
            cursor = new
            {
                session_id = session,
                offset
            },
            close
        });

    // What Dropbox has when it refuses a part it already took: the answer to the first try was lost.
    private static long Confirmed(DropboxRefusal? refusal, long offset, long read, long size)
    {
        var error = refusal?.Error ?? default;
        long has = DropboxErrors.Union(error) switch
        {
            IncorrectOffset when DropboxErrors.Field(error, CorrectOffset) is
                { ValueKind: JsonValueKind.Number } field && field.TryGetInt64(out var given)
                => given,
            SessionClosed => size,
            _ => offset
        };
        return has > offset && has <= read ? has : offset;
    }

    // Whether the longest wait of the retry schedule is still ahead, even with the most jitter.
    private static bool StillGrows(EngineSettings.BackoffSettings backoff, int failures) =>
        backoff.RetryDelay(failures, static () => 1).TotalSeconds < backoff.MaximumBackoffSeconds;

    // A local reader whose proof ended with the check of the end has let go of its file; nothing can
    // be read again then.
    private static bool CanReadAgain(UploadItem item) =>
        item.Content.CanSeek && item.Content.Length == item.Source.Size;

    private static Task<WriteResult[]> Finish(DropboxApi api, IReadOnlyList<UploadItem> items,
        (int First, Stage? Second)[] pending, CancellationToken ct) =>
        api.CommitAsync<WriteResult[]>(async token =>
        {
            bool solo = pending.Length == 1;
            var args = pending.Select(p =>
                new { cursor = p.Second!.Cursor, commit = p.Second.Commit }).ToArray();
            using var empty = solo ? new ByteArrayContent([]) : null;
            var step = solo ? UploadSessionFinish : UploadSessionFinishBatch;
            var (body, failure) = await api.WriteAsync(step,
                solo ? JsonSerializer.Serialize(args[0]) : JsonSerializer.Serialize(new
                {
                    entries = args
                }), empty, token, itemPath: solo ? items[pending[0].First].RemotePath : null);
            if (failure != null)
                return Enumerable.Repeat(failure, pending.Length).ToArray();
            WriteResult Result(int j, JsonElement m) =>
                Verified(items[pending[j].First], m, pending[j].Second!.Digest);
            return api.Confirmed(step, body, solo ? [Result(0, body)]
                : DropboxReplyShapes.Batch(step, body, pending.Length, Result)).ToArray();
        }, ct);

    private static WriteResult Verified(UploadItem item, JsonElement reply, string digest)
    {
        try
        {
            return DropboxEntries.Written(reply, item.RemotePath, TagFile, item.Source.Size,
                digest);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException
            or JsonException or FormatException or KeyNotFoundException)
        {
            return DropboxErrors.Unknown;
        }
    }

    internal sealed class Body(Stream source, long count, bool last, ContentHash hash,
        PairActivitySlot.OperationScope? activity, long offset, int bufferBytes,
        PairActivitySlot.WorkingFile? file = null) : HttpContent
    {
        public WriteResult? Failure
        {
            get; private set;
        }
        protected override bool TryComputeLength(out long length)
        {
            length = count;
            return true;
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, default);
        // One function: each block is read, hashed, sent and counted in this order over one buffer.
        protected override async Task SerializeToStreamAsync(Stream stream,
            TransportContext? context, CancellationToken ct)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(bufferBytes);
            try
            {
                long remaining = count;
                do
                {
                    int read;
                    try
                    {
                        read = remaining == 0 ? 0 : await source.ReadAsync(
                            buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), ct);
                        if (read == 0 && remaining != 0)
                            throw new EndOfStreamException();
                        remaining -= read;
                        if (last && remaining == 0 && await source.ReadAsync(new byte[1], ct) != 0)
                        {
                            Failure = DropboxErrors.Failure(Outcome.Permanent,
                                TextKey.FailLocalInUse);
                            throw new IOException();
                        }
                        if (remaining == 0)
                            Release();
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested
                        && e is IOException or UnauthorizedAccessException
                        or ObjectDisposedException)
                    {
                        Failure ??= Unread;
                        throw;
                    }
                    var position = offset + count - remaining;
                    // A part that is sent again was read before; each byte counts once.
                    int seen = (int)Math.Clamp(hash.TotalBytes - (position - read), 0, read);
                    hash.Append(buffer.AsSpan(seen, read - seen));
                    await stream.WriteAsync(buffer.AsMemory(0, read), ct);
                    file?.Update(position);
                    activity?.Update(position);
                } while (remaining > 0);
            }
            finally
            {
                Release();
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        // Whatever comes after the bytes of this part, a pause of Dropbox included, does not hold the
        // file.
        private void Release() => (source as LocalReadStream)?.Release();
    }
}
