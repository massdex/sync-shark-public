using System.Buffers;
using System.Globalization;
using System.Net;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Streams bytes once into a conditional single commit or a bounded upload session.</summary>
public sealed class UploadContent
{
    private sealed record Stage(object Cursor, object Commit, string Digest);
    private static object Commit(UploadItem item) => new {
        path = item.RemotePath, mode = item.IfRev == null ? (object)"add" : new Dictionary<string,string> { [Tag] = "update", ["update"] = item.IfRev },
        autorename = false, strict_conflict = true, client_modified = new DateTime(item.Source.MtimeTicks, DateTimeKind.Utc).ToString(ClientModifiedFormat, CultureInfo.InvariantCulture) };
    private static WriteResult Unread => DropboxErrors.Failure(Outcome.Permanent, TextKey.FailLocalUnreadable);

    // One upload owns stream, session offsets and per-entry completion from start to finish.
    internal static async Task<IReadOnlyList<WriteResult>> Send(DropboxApi api, IReadOnlyList<UploadItem> items, CancellationToken ct)
    {
        var results = new WriteResult[items.Count];
        foreach (var indexes in Enumerable.Range(0, items.Count).Chunk(Routes.MaxEntries(UploadSessionFinishBatch)))
        {
            var staged = await Task.WhenAll(indexes.Select(i => StageItem(api, items, i, indexes.Length == 1, results, ct)));
            var pending = indexes.Zip(staged).Where(p => p.Second != null).ToArray();
            if (pending.Length == 0) continue;
            using var finishing=PairActivitySlot.Show(new(PairActivityKind.FinishUpload,WriteSide:Side.Remote,
                WritePath:pending.Length==1?items[pending[0].First].RemoteRelativePath:null,ItemCount:pending.Length));
            WriteResult[] finished;
            try {finished=await Finish(api,items,pending,ct);} catch(OperationCanceledException) when(ct.IsCancellationRequested){finished=Enumerable.Repeat(WriteResult.Cancelled,pending.Length).ToArray();}
            for (int j = 0; j < pending.Length; j++) results[pending[j].First] = finished[j];
        }
        return results;
    }
    private static async Task<Stage?> StageItem(DropboxApi api, IReadOnlyList<UploadItem> items, int i, bool single, WriteResult[] results, CancellationToken ct)
    {
        try {
        var item = items[i];
        if (item.Source.Size < 0 || item.Source.IsFolder || !item.Content.CanRead ||
            (item.Content.CanSeek && (item.Content.Position != 0 || item.Content.Length != item.Source.Size)))
        { results[i] = Unread; return (Stage?)null; }
        item.File?.Start(Op.Upload,item.RemoteRelativePath!,total:item.Source.Size);
        using var activity=PairActivitySlot.Show(new(PairActivityKind.Upload,Side.Local,Side.Remote,item.LocalRelativePath,item.RemoteRelativePath,items.Count,i+1,item.Source.Size>0?0:null,item.Source.Size>0?item.Source.Size:null)
            {Reason=Text.Get(item.IfRev==null?TextKey.ReasonAddRemote:TextKey.ReasonUpdateRemote)});
        using var hash = new ContentHash();
        var commit = Commit(item);
        if (single && item.Source.Size <= Routes.ContentRequestBytes)
        {
            using var body = new Body(item.Content, item.Source.Size, true, hash, activity, 0, true,item.File);
            results[i] = await api.CommitAsync(async token => {
                var (reply, failure) = await api.WriteAsync(Upload, JsonSerializer.Serialize(commit), body, token,itemPath:item.RemoteRelativePath ?? item.RemotePath);
                return body.Failure ?? failure ?? Verified(item, reply, hash.Finish());
            }, ct);
            return null;
        }
        long offset = 0; string? session = null;
        do {
            long length = Math.Min(item.Source.Size - offset, Routes.ContentRequestBytes);
            bool close = offset + length == item.Source.Size;
            object arg = session == null ? new { close } : new { cursor = new { session_id = session, offset }, close };
            using var body = new Body(item.Content, length, close, hash, activity, offset, false,item.File);
            var (reply, failure) = await api.WriteAsync(session == null ? UploadSessionStart : UploadSessionAppend, JsonSerializer.Serialize(arg), body, ct,itemPath:item.RemoteRelativePath ?? item.RemotePath);
            if ((body.Failure ?? failure) is {} error) { results[i] = error.Outcome == Outcome.Lost ? error with { Outcome = Outcome.Transient } : error; return null; }
            if (session == null && (session = StringValue(DropboxErrors.Field(reply, SessionId))) is null or "")
            { results[i] = DropboxErrors.Failure(Outcome.Transient, TextKey.DropboxRefused); return null; }
            offset += length;
        } while (offset < item.Source.Size);
        api.Limiter.TransferFinished(true);
        return new Stage(new { session_id = session, offset }, commit, hash.Finish());
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){results[i]=WriteResult.Cancelled;return null;}
    }
    private static Task<WriteResult[]> Finish(DropboxApi api,IReadOnlyList<UploadItem> items,(int First,Stage? Second)[] pending,CancellationToken ct) =>
        api.CommitAsync<WriteResult[]>(async token => {
            bool solo = pending.Length == 1;
            var args = pending.Select(p => new { cursor = p.Second!.Cursor, commit = p.Second.Commit }).ToArray();
            using var empty = solo ? new ByteArrayContent([]) : null;
            var (body, failure) = await api.WriteAsync(solo ? UploadSessionFinish : UploadSessionFinishBatch,
                solo ? JsonSerializer.Serialize(args[0]) : JsonSerializer.Serialize(new { entries = args }), empty, token,itemPath:solo?items[pending[0].First].RemotePath:null);
            if (failure != null) return Enumerable.Repeat(failure, pending.Length).ToArray();
            WriteResult Result(int j, JsonElement m) => Verified(items[pending[j].First], m, pending[j].Second!.Digest);
            return solo ? [Result(0, body)] : DropboxReplyShapes.Batch(UploadSessionFinishBatch, body, pending.Length, Result).ToArray();
        }, ct);

    private static WriteResult Verified(UploadItem item, JsonElement reply, string digest)
    {
        try { return DropboxEntries.Written(reply, item.RemotePath, TagFile, item.Source.Size, digest); }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or JsonException or FormatException or KeyNotFoundException) { return DropboxErrors.Unknown; }
    }

    internal sealed class Body(Stream source, long count, bool last, ContentHash hash, PairActivitySlot.OperationScope? activity,long offset,bool direct,PairActivitySlot.WorkingFile? file=null) : HttpContent
    {
        public WriteResult? Failure { get; private set; }
        protected override bool TryComputeLength(out long length) { length = count; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(EngineSettings.StreamCopyBufferBytes);
            try {
                long remaining = count;
                do {
                    int read;
                    try {
                        read = remaining == 0 ? 0 : await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), ct);
                        if (read == 0 && remaining != 0) throw new EndOfStreamException();
                        remaining -= read;
                        if (last && remaining == 0 && await source.ReadAsync(new byte[1], ct) != 0) { Failure = DropboxErrors.Failure(Outcome.Permanent, TextKey.FailLocalInUse); throw new IOException(); }
                    } catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or UnauthorizedAccessException or ObjectDisposedException) { Failure ??= Unread; throw; }
                    hash.Append(buffer.AsSpan(0, read));
                    await stream.WriteAsync(buffer.AsMemory(0, read), ct);
                    var position=offset+count-remaining;
                    file?.Update(position);
                    activity?.Update(position,direct && remaining==0);
                } while (remaining > 0);
            } finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
    }
}
