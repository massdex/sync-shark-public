using System.Net;
using SyncShark.Dropbox;
using static SyncShark.Google.DriveApi;

namespace SyncShark.Google;

// The stage must not see EOF until the version and membership still match, even for an empty file.
internal sealed class DriveMedia(Stream source, Func<CancellationToken, Task> verify) : Stream
{
    // One Drive transfer route owns admission, version checks and final slot release around the response stream, so splitting the route would hand off the resource lifetime it is responsible for.
    internal static (Func<string, (string Id, string Parent, string Version, string? Head), CancellationToken, Task<Stream>> Download,
        Func<CancellationToken, Task<IDisposable>> Admit, Action<bool> Finished) Transfers(DriveApi api, EngineSettings settings, Func<CancellationToken, Task<string>> currentAccess)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.InitialLimiterLevel);
        var slots = new TransferSlots(settings.InitialLimiterLevel);
        // All requests admitted before a refusal belong to the same busy period.
        object round = new();
        return (OpenAsync, slots.AdmitAsync, slots.Finished);

        async Task<Stream> OpenAsync(string path,
            (string Id, string Parent, string Version, string? Head) rev, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rev.Parent);
            ArgumentException.ThrowIfNullOrWhiteSpace(rev.Version);
            var url = FileUrl(rev.Id);
            var slot = await slots.AdmitAsync(ct);
            var admitted = Volatile.Read(ref round);
            void SlowDown()
            {
                if (Interlocked.CompareExchange(ref round, new object(), admitted) == admitted) slots.SlowDown();
            }
            var transfer = (SlowDown: (Action)SlowDown, Limit: settings.LogReadBufferBytes);
            HttpResponseMessage? response = null;
            try
            {
                // The caller may be retrying a failed final check. Reject stale data before fetching the body.
                await VerifyAsync(api, currentAccess, path, rev, ct, transfer);
                var access = await currentAccess(ct);
                try { response = await api.RequestAsync($"{url}?{Route("media")}", access, ct, transfer: transfer); }
                catch (HttpRequestException e) when (OfItem(path, e) is { } answer) { throw answer; }
                var body = new DriveMedia(await response.Content.ReadAsStreamAsync(ct),
                    token => VerifyAsync(api, currentAccess, path, rev, token, transfer));
                return ResponseStream.Open(response, body, ct, outcome =>
                {
                    slots.Finished(outcome == ResponseStream.BodyOutcome.Completed);
                    slot.Dispose();
                });
            }
            catch
            {
                slot.Dispose();
                response?.Dispose();
                throw;
            }
        }
    }

    // What Drive answered about the item itself: it is gone, or its content is not given. Null for a failure that says nothing about it.
    private static Exception? OfItem(string path, HttpRequestException error) => error.StatusCode switch
    {
        HttpStatusCode.NotFound => new ChangedUnderneathException(path),
        HttpStatusCode.Forbidden => new ItemFailedException(path, TextKey.FailRemoteUnreadable, null),
        _ => null
    };

    internal static async Task VerifyAsync(DriveApi api, Func<CancellationToken, Task<string>> currentAccess, string path,
        (string Id, string Parent, string Version, string? Head) rev, CancellationToken ct,
        (Action SlowDown, int Limit)? transfer)
    {
        var access = await currentAccess(ct); // Outside the try: a refused sign-in says nothing about the item.
        try
        {
            using var reply = await api.SendAsync($"{FileUrl(rev.Id)}?fields={Route("revisionFields")}", access, ct, transfer: transfer);
            var file = reply.RootElement;
            if (!Available(file) || Value(file, "id") != rev.Id || Parent(file) != rev.Parent ||
                Value(file, "version") != rev.Version || Value(file, "headRevisionId") != rev.Head)
                throw new ChangedUnderneathException(path);
        }
        catch (HttpRequestException e) when (OfItem(path, e) is { } answer) { throw answer; }
    }

    private Task? verification;
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        var read = await source.ReadAsync(buffer, ct);
        if (read == 0 && !buffer.IsEmpty) await (verification ??= verify(ct));
        return read;
    }

    // ResponseStream forwards all reads to the memory overload. The response owns the source.
    public override bool CanRead => source.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
