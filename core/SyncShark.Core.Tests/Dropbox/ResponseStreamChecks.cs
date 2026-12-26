using System.Net;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>How the body of a download ends: only one read to its end counts as a finished transfer,
/// and every ending gives back the transfer slot and the response.</summary>
internal static class ResponseStreamChecks
{
    public static async Task Run()
    {
        // The end is reported before disposal, and once however often it is read.
        await Ends("whole", new Source([1, 2, 3]), 2, async (body, provider, _) =>
        {
            var buffer = new byte[8];
            var total = await body.ReadAsync(buffer.AsMemory(0, 1));
            Check.Require(total == 1 && await RateLimitChecks.Capacity(provider) == 0,
                "a positive prefix was credited as a completed transfer");
            int read;
            while ((read = await body.ReadAsync(buffer.AsMemory())) > 0)
                total += read;
            Check.Require(total == 3 && await body.ReadAsync(buffer.AsMemory()) == 0,
                "body bytes were not forwarded");
            Check.Require(await RateLimitChecks.Capacity(provider) == 2,
                "EOF did not finish the transfer before disposal");
            await body.DisposeAsync();
            // At level two a second credit for the same body would make this one raise the level.
            await provider.WithTransferAsync(() => Task.FromResult(true), default);
        });
        await Ends("failed", new Source([]) { Failure = new IOException() }, 1,
            async (body, _, _) =>
        {
            await Throws<IOException>(() =>
                body.ReadAtLeastAsync(new byte[4], 1, throwOnEndOfStream: false).AsTask());
            await body.DisposeAsync();
        });
        await Ends("cancelled", new Source([]) { Blocks = true }, 1, async (body, _, stop) =>
        {
            var reading = body.ReadAsync(new byte[4]).AsTask();
            stop.Cancel();
            await Throws<OperationCanceledException>(() => Arrived("the end of a cancelled read",
                reading));
            await body.DisposeAsync();
        });
        await Ends("abandoned", new Source([1, 2, 3]), 1, async (body, _, _) =>
        {
            _ = await body.ReadAsync(new byte[1].AsMemory());
            await body.DisposeAsync();
        });
        // A source that cannot be closed still gives back the response, and its error is not lost.
        var closeError = new IOException();
        await Ends("source not closed", new Source([]) { CloseFailure = closeError }, 1,
            async (body, _, _) =>
        {
            var thrown = await Throws<IOException>(() => body.DisposeAsync().AsTask());
            Check.Require(ReferenceEquals(thrown, closeError), "source close error was replaced");
        });
    }

    private static async Task Ends(string name, Source source, int capacity,
        Func<Stream, DropboxProvider, CancellationTokenSource, Task> use)
    {
        var content = new Reply(source);
        using var http = new HttpClient(new ReplyWire((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content })));
        var provider = Provider(new DropboxApi(http, TimeProvider.System, SettingsParser.Load() with
        {
            InitialLimiterLevel = 1
        }, new Loop.RepairChecks.Log()));
        using var stop = new CancellationTokenSource();
        var (body, _) = await provider.Content("/File", false, stop.Token);
        await use(body, provider, stop);
        Check.Require(source.Closed && content.Disposed,
            name + ": the source or the response was not released");
        Check.Require(await RateLimitChecks.Capacity(provider) == capacity,
            name + ": the transfer slot was kept, or the body was credited wrongly");
    }

    private static async Task<T> Throws<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T error)
        {
            return error;
        }
        throw new InvalidDataException("The end of the body hid its " + typeof(T).Name);
    }

    private sealed class Source(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        internal IOException? Failure, CloseFailure;
        internal bool Blocks, Closed;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (Failure != null)
                throw Failure;
            if (Blocks)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            if (CloseFailure != null)
                throw CloseFailure;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            Dispose(true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Reply(Stream body) : HttpContent
    {
        internal bool Disposed;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new InvalidOperationException("the body was buffered");
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken ct) =>
            Task.FromResult(body);
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
