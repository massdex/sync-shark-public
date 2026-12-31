using System.Net;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Sends the contents of the small files of one group together: their sessions, their packs
/// and the answer for each file.</summary>
internal static class JoinedUpload
{
    /// <summary>Returns what the save needs of each accepted file; every other one has its
    /// result.</summary>
    internal static async Task<Dictionary<int, UploadContent.Stage>> Send(DropboxApi api,
        IReadOnlyList<UploadItem> items, IReadOnlyCollection<int> chosen, WriteResult[] results,
        CancellationToken ct)
    {
        var stages = new Dictionary<int, UploadContent.Stage>();
        foreach (var i in chosen)
            results[i] = UploadContent.Begin(items[i])!;
        int[] files = [.. chosen.Where(i => results[i] == null)];
        if (files.Length == 0)
            return stages;
        using var activity = PairActivitySlot.Show(new(PairActivityKind.Upload, Side.Local,
            Side.Remote, ItemCount: files.Length));
        try
        {
            var (sessions, failure) = await StartSessions(api, files.Length, ct);
            if (failure != null)
                foreach (var i in files)
                    results[i] = failure;
            foreach (var pack in files.Zip(sessions).Chunk(Routes.UploadPackFiles))
                await SendPack(api, items, pack, stages, results, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            foreach (var i in files)
                results[i] ??= WriteResult.Cancelled;
        }
        return stages;
    }

    // One session for each file, or none and the result of all of them.
    private static async Task<(string[] Sessions, WriteResult? Failure)> StartSessions(
        DropboxApi api, int count, CancellationToken ct)
    {
        DropboxRefusal? refusal = null;
        var (reply, failure) = await api.WriteAsync(UploadSessionStartBatch,
            JsonSerializer.Serialize(new
            {
                num_sessions = count
            }), null, ct, refused: answer => refusal = answer);
        if (failure != null)
            return ([], refusal?.Status is null or HttpStatusCode.TooManyRequests
                or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError
                ? failure with { Outcome = Outcome.Transient } : Alone);
        var ids = DropboxErrors.Field(reply, SessionIds);
        string[] sessions = ids.ValueKind == JsonValueKind.Array
            ? [.. ids.EnumerateArray().Select(id => StringValue(id) ?? "")] : [];
        bool whole = sessions.Length == count
            && sessions.Distinct().Count(id => id.Length > 0) == count;
        return whole ? (sessions, null)
            : ([], DropboxErrors.Failure(Outcome.Transient, TextKey.DropboxRefused));
    }

    // The answer speaks of the request, not of one file: each file goes by itself next time, and its
    // own answer tells what is wrong with it.
    private static WriteResult Alone => DropboxErrors.Failure(Outcome.Changed, TextKey.FailChanged);

    // Reads the files of one pack one behind the other; one that fails has its result and leaves
    // nothing. Each pack has a buffer of its own: an answer can arrive while the network still reads
    // the body.
    private static async Task<(byte[] Buffer, int Used, List<(int File, string Session,
        string Digest)> Read)> ReadPack(DropboxApi api, IReadOnlyList<UploadItem> items,
        (int File, string Session)[] pack, WriteResult[] results, CancellationToken ct)
    {
        var buffer = new byte[pack.Sum(p => items[p.File].Source.Size)];
        var read = new List<(int File, string Session, string Digest)>();
        int used = 0;
        foreach (var (i, session) in pack)
        {
            using var content = items[i].Content;
            int length = (int)items[i].Source.Size;
            using var hash = new ContentHash();
            using var file = new UploadContent.Body(content, length, true, hash, null, 0,
                api.Settings.StreamCopyBufferBytes, items[i].File);
            try
            {
                await file.CopyToAsync(new MemoryStream(buffer, used, length), ct);
            }
            catch (Exception) when (file.Failure != null)
            {
                results[i] = file.Failure;
                continue; // The next file writes over what was read of this one.
            }
            used += length;
            read.Add((i, session, hash.Finish()));
        }
        return (buffer, used, read);
    }

    private static async Task SendPack(DropboxApi api, IReadOnlyList<UploadItem> items,
        (int File, string Session)[] pack, Dictionary<int, UploadContent.Stage> stages,
        WriteResult[] results, CancellationToken ct)
    {
        var (buffer, used, read) = await ReadPack(api, items, pack, results, ct);
        if (read.Count == 0)
            return;
        DropboxRefusal? refusal = null;
        using var body = new ByteArrayContent(buffer, 0, used);
        var entries = read.Select(f => new
        {
            cursor = new
            {
                session_id = f.Session,
                offset = 0
            },
            length = items[f.File].Source.Size,
            close = true
        });
        var (reply, failure) = await api.WriteAsync(UploadSessionAppendBatch,
            JsonSerializer.Serialize(new
            {
                entries
            }), body, ct, refused: answer => refusal = answer);
        // Only a pause and a request that was never sent leave nothing in doubt.
        bool waits = failure?.Outcome == Outcome.Transient
            && refusal?.Status is null or HttpStatusCode.TooManyRequests;
        var answers = failure != null ? Enumerable.Repeat(failure, read.Count).ToArray()
            : DropboxReplyShapes.Batch(UploadSessionAppendBatch, reply, read.Count,
                static (_, _) => new(Outcome.Done, null, null, null));
        foreach (var ((i, session, digest), answer) in read.Zip(answers))
            if (answer.Outcome == Outcome.Done)
                stages[i] = UploadContent.Staged(api, items[i], session, digest);
            else
                results[i] = waits ? answer : Alone;
        api.Limiter.Transfers.Finished(answers.Any(answer => answer.Outcome == Outcome.Done));
    }
}
