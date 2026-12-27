using System.Net;
using SyncShark.Cli.Shared;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class RateLimitChecks
{
    private static readonly DeleteItem[] OneFile = [new("/File", null)];

    internal sealed class Clock : TimeProvider
    {
        public long Ticks;
        /// <summary>What the device's clock shows; unset, it is the machine's own.</summary>
        public DateTimeOffset? Utc;
        public override DateTimeOffset GetUtcNow() => Utc ?? base.GetUtcNow();
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }
    /// <summary>How many transfers may run at once, counted by starting them; each is cancelled, so
    /// none of them raises the level.</summary>
    internal static async Task<int> Capacity(DropboxProvider provider)
    {
        using var stop = new CancellationTokenSource();
        var started = new List<Task<bool>>();
        var running = 0;
        int before;
        do
        {
            before = running;
            started.Add(provider.WithTransferAsync(async () =>
            {
                running++;
                await Task.Delay(Timeout.Infinite, stop.Token);
                return true;
            }, stop.Token));
        } while (running > before);
        stop.Cancel();
        foreach (var transfer in started)
            try
            {
                await Arrived("the end of a cancelled transfer", transfer);
                throw new InvalidDataException("A cancelled transfer was admitted");
            }
            catch (OperationCanceledException) { }
        return running;
    }

    public static async Task Run()
    {
        await WriteOnlyPause();
        await OverlappingPauses();
        await PauseLines();
        await TransferLevel();
        await GrowthAfterSlowDown();
    }

    // A pause for writes alone is no wait for a read; a write that waits says so, and a cancelled one
    // was never sent.
    private static async Task WriteOnlyPause()
    {
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => ++calls == 1
            ? Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyWriteOperations))
            : Json(FolderReply)));
        var provider = Provider(BoundApi(http, new Clock()));
        await provider.DeleteAsync(OneFile, default);
        var observed = PairActivitySlot.Current.Value = new();
        await provider.ReadOneAsync("/File", default);
        Check.Require(observed.Wait == null && calls == 2, "Read inherited a write-only floor");
        using var stop = new CancellationTokenSource();
        var pending = provider.CreateFoldersAsync(["/Pair/Waiting"], stop.Token);
        Check.Require(observed.Wait is { Kind: PairActivityKind.WaitForDropbox,
            RetryAtUtc: not null, ReadPath: "/Pair/Waiting" },
            "Actual limited wait was not reported");
        stop.Cancel();
        Check.Require((await Arrived("the cancelled folder", pending)).Single()
            == WriteResult.Cancelled && calls == 2,
            "cancel before submission was reported as an uncertain effect");
        Check.Require(observed.Wait == null, "Cancelled limiter wait persisted");
    }

    // Two requests are under way when Dropbox asks to slow down: the later, shorter answer leaves the
    // pause as it is. Without a named time the client still waits.
    private static async Task OverlappingPauses()
    {
        var clock = new Clock();
        var late = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => ++calls switch
        {
            1 => late.Task,
            2 => Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests)),
            3 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)),
            _ => Json(FolderReply)
        }));
        var provider = Provider(BoundApi(http, clock));
        Task<bool> Paused() => HeldBack(ct => provider.ReadOneAsync("/File", ct));
        Task Refused(Task<(Outcome Outcome, object? Value)> call) => Check.Within("a refused read",
            async ct => Check.Require((await call.WaitAsync(ct)).Outcome == Outcome.Transient,
                "a request to slow down was not a passing refusal"));
        Task<(Outcome, object?)> Read() =>
            provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null, default);
        var first = Read();
        await Refused(Read());
        clock.Ticks += DispatcherChecks.Named.Ticks / 2;
        var none = DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests);
        none.Headers.RetryAfter = new(TimeSpan.Zero);
        late.SetResult(none);
        await Refused(first);
        Check.Require(await Paused(), "overlap shortened authorization floor");
        clock.Ticks += DispatcherChecks.Named.Ticks / 2;
        await Refused(Read());
        Check.Require(calls == 3 && await Paused(), "missing delay must back off");
    }

    // The log says how long the pause is: a longer one gets its line, one that is not longer gets
    // none, also when it ends later. The next busy period starts again with a line.
    private static async Task PauseLines()
    {
        var clock = new Clock();
        var lines = new List<string>();
        var replies = new Queue<Task<HttpResponseMessage>>();
        using var http = new HttpClient(new ReplyWire((_, _) => replies.Dequeue()));
        var provider = Provider(new DropboxApi(http, clock, SettingsParser.Load(),
            new Loop.RepairChecks.Log(line => lines.Add(RunEvent.Parse(line).Detail))));
        // All requests are under way before the first answer.
        var answers = new[] { (1, 0), (300, 0), (300, 0), (300, 5), (7, 1), (2, 300) }
            .Select(pause =>
            {
                var reply = new TaskCompletionSource<HttpResponseMessage>();
                replies.Enqueue(reply.Task);
                return (Pause: pause, Reply: reply, Read: provider.CallRouteAsync(
                    DropboxProtocol.GetMetadata, "{}", null, 0, null, default));
            }).ToArray();
        foreach (var ((seconds, later), reply, read) in answers)
        {
            clock.Ticks += TimeSpan.FromSeconds(later).Ticks;
            var busy = DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests);
            busy.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
            reply.SetResult(busy);
            await Arrived("a refused read", read);
        }
        Check.Require(lines.SequenceEqual(new[] { "1", "300", "2" }.Select(seconds =>
            Text.Get(TextKey.WaitTooManyRequests, (TextArg.Seconds, seconds)))),
            "The pauses were told as: " + string.Join(" | ", lines));
    }

    // One transfer at a time until the first one has finished. An upload without bytes takes no slot
    // and counts for none.
    private static async Task TransferLevel()
    {
        using var http = new HttpClient(new ReplyWire((_, _) => Json("{}")));
        var provider = Provider(new DropboxApi(http, TimeProvider.System, SettingsParser.Load() with
        {
            InitialLimiterLevel = 1
        }, new Loop.RepairChecks.Log()));
        Check.Require(await Capacity(provider) == 1, "second transfer bypassed capacity");
        var (outcome, _) = await provider.CallRouteAsync(DropboxProtocol.Upload, "{}",
            new MemoryStream(), 0, null, default);
        Check.Require(outcome == Outcome.Done && await Capacity(provider) == 1,
            $"an upload without bytes ended as {outcome} or grew capacity");
        await provider.WithTransferAsync(() => Task.FromResult(true), default);
        Check.Require(await Capacity(provider) == 2, "successful transfer did not grow capacity");
    }

    // A slow-down halves the level and begins a new round; from then on only a full round adds one.
    private static async Task GrowthAfterSlowDown()
    {
        var clock = new Clock();
        using var http = new HttpClient(new ReplyWire((_, _) =>
            Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests))));
        var provider = Provider(new DropboxApi(http, clock, SettingsParser.Load() with
        {
            InitialLimiterLevel = 4
        }, new Loop.RepairChecks.Log()));
        await provider.WithTransferAsync(() => Task.FromResult(true), default);
        await provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null, default);
        clock.Ticks += DispatcherChecks.Named.Ticks;
        var levels = new List<int> { await Capacity(provider) };
        for (var finished = 0; finished < 5; finished++)
        {
            await provider.WithTransferAsync(() => Task.FromResult(true), default);
            levels.Add(await Capacity(provider));
        }
        Check.Require(levels.SequenceEqual([2, 2, 3, 3, 3, 4]),
            "the level after a slow-down went " + string.Join(",", levels));
    }
}
