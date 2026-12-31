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
        await Check.All(
            new("SharedExtension", () => MovedFloor(2, 28)),
            new("ShorterLater", () => MovedFloor(8, 5)),
            new("DuringRegistration", () => MovedFloor(0, 30, during: true)),
            new("CancelledRead", () => MovedFloor(2, 28, cancel: true)),
            new("WriteBothFloors", () => MovedFloor(2, 28, write: true)),
            new(nameof(LongerWaitIsShown), LongerWaitIsShown),
            new(nameof(LaterEndIsShown), LaterEndIsShown),
            new(nameof(RetryBehindPause), RetryBehindPause),
            new(nameof(RetryShowsDuringFirstSyncRead), RetryShowsDuringFirstSyncRead),
            new(nameof(SendBesideRead), SendBesideRead),
            new(nameof(RetriedPartSends), RetriedPartSends),
            new(nameof(ManyWaitsStayCheap), ManyWaitsStayCheap));
        await WriteOnlyPause();
        await OverlappingPauses();
        await PauseLines();
        await TransferLevel();
        await GrowthAfterSlowDown();
    }

    private sealed class Registration : TimeProvider
    {
        internal readonly FakeTimeProvider Time = new();
        internal Action? BeforeTimer;
        internal int Timers;
        public override long TimestampFrequency => Time.TimestampFrequency;
        public override long GetTimestamp() => Time.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => Time.GetUtcNow();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            BeforeTimer?.Invoke();
            var timer = Time.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref Timers);
            return timer;
        }
    }

    private static async Task MovedFloor(int after, int seconds, bool during = false, bool cancel = false, bool write = false)
    {
        var clock = new Registration();
        var start = clock.GetUtcNow();
        var late = new TaskCompletionSource<HttpResponseMessage>();
        int sent = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => Interlocked.Increment(ref sent) switch
        {
            1 => late.Task,
            2 => Task.FromResult(Busy(10, write)),
            _ => Json(FolderReply)
        }));
        var provider = Provider(BoundApi(http, clock));
        Task<(Outcome Outcome, object? Value)> Call(bool upload = false, CancellationToken ct = default) =>
            provider.CallRouteAsync(upload ? DropboxProtocol.UploadSessionStart : DropboxProtocol.GetMetadata,
                "{}", upload ? new MemoryStream() : null, 0, null, ct);
        var pending = Call();
        Check.Require((await Call()).Outcome == Outcome.Transient, "First refusal lost");
        var changes = new List<DateTimeOffset?>();
        PairActivitySlot? slot = null;
        slot = PairActivitySlot.Current.Value = new(() => changes.Add(slot!.Wait?.RetryAtUtc));
        using var stop = new CancellationTokenSource();
        void Move() => late.SetResult(Busy(seconds, false));
        if (during) clock.BeforeTimer = () =>
        {
            clock.BeforeTimer = null;
            Move();
        };
        using var advance = after == 0 ? null : clock.Time.CreateTimer(_ => Move(), null, TimeSpan.FromSeconds(after), Timeout.InfiniteTimeSpan);
        var first = Call(write, stop.Token);
        var second = write || during ? null : Call();
        if (advance != null) Check.Require(clock.Time.AdvanceToNextTimer(), "No second refusal");
        Check.Require((await pending).Outcome == Outcome.Transient, "Later refusal lost");
        var due = start.AddSeconds(after + seconds);
        await Host.HostWaits.Until("all obsolete delays replaced", () => Volatile.Read(ref clock.Timers) == (second == null ? 2 : 4));
        lock (slot)
            Check.Require(sent == 2 && slot.Wait?.RetryAtUtc == due && changes.SequenceEqual([start.AddSeconds(10), due]),
                "The busy period ended or still shows the old time");
        if (cancel)
        {
            stop.Cancel();
            try
            {
                await first;
                throw new InvalidDataException("Cancelled read was sent");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            lock (slot) Check.Require(slot.Wait?.RetryAtUtc == due, "Cancellation hid a live wait");
        }
        int expected = second == null || cancel ? 1 : 2;
        for (int n = 0; n < expected; n++)
            Check.Require(clock.Time.AdvanceToNextTimer() && clock.GetUtcNow() == due, "Obsolete timer left behind");
        if (!cancel) Check.Require((await Arrived("first admission", first)).Outcome == Outcome.Done, "First request failed");
        if (second != null) Check.Require((await Arrived("second admission", second)).Outcome == Outcome.Done, "Second request failed");
        Check.Require(sent == 2 + expected && slot.Wait == null && !clock.Time.AdvanceToNextTimer(), "Extra request, wait or delay");
        Console.WriteLine($"PASS floor after={after} seconds={seconds} during={during} cancel={cancel} write={write}");
    }

    private static HttpResponseMessage Busy(int seconds, bool writesOnly = false)
    {
        var refusal = DispatcherChecks.SlowDown(writesOnly
            ? DropboxProtocol.TooManyWriteOperations : DropboxProtocol.TooManyRequests);
        refusal.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        return refusal;
    }
    private static PairActivityInfo Pause(DateTimeOffset due, string? name = null) =>
        new(PairActivityKind.WaitForDropbox, ReadPath: name, RetryAtUtc: due);
    private static void Shown(PairActivitySlot slot, PairActivityInfo? expected, string when)
    {
        lock (slot)
            Check.Require(slot.Wait == expected, $"{when}: {slot.Wait}, not {expected}");
    }
    private static async Task Cancelled(Task work)
    {
        try
        {
            await Check.Within("the end of a cancelled read", ct => work.WaitAsync(ct));
            throw new InvalidDataException("A cancelled read came to its end");
        }
        catch (OperationCanceledException) { }
    }

    // The wait that ends last is shown, whichever began first, and it stays when the other has ended.
    private static async Task LongerWaitIsShown()
    {
        foreach (var readFirst in new[] { true, false })
        {
            var clock = new FakeTimeProvider();
            var start = clock.GetUtcNow();
            var calls = 0;
            using var http = new HttpClient(new ReplyWire((request, _) => ++calls switch
            {
                1 => Task.FromResult(Busy(30, writesOnly: true)),
                2 => Task.FromResult(Busy(10)),
                _ => Json(Routes.NameOf(request.RequestUri) == DropboxProtocol.GetMetadata
                    ? FolderReply : "{}")
            }));
            var provider = Provider(BoundApi(http, clock));
            await provider.DeleteAsync(OneFile, default);
            await provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null, default);
            var slot = PairActivitySlot.Current.Value = new();
            Task Read() => provider.ReadOneAsync("/File", default);
            Task Send() => provider.UploadAsync([new(new MemoryStream([1]), "/Sent", null,
                new(false, 1, 1, DateTime.UnixEpoch.Ticks), "Sent", "Sent", new())], default);
            var first = readFirst ? Read() : Send();
            var second = readFirst ? Send() : Read();
            var last = Pause(start.AddSeconds(30), "Sent") with { WriteSide = Side.Remote };
            Shown(slot, last, $"both wait, the read first {readFirst}");
            clock.AdvanceToNextTimer();
            await Check.Within("the end of the read", (readFirst ? first : second).WaitAsync);
            Shown(slot, last, $"the read has ended, the read first {readFirst}");
            clock.AdvanceToNextTimer();
            await Check.Within("the end of the upload", (readFirst ? second : first).WaitAsync);
            Shown(slot, null, "after both");
        }
    }

    // Of two waits the shorter one, of eight seconds, begins five seconds later and so ends last.
    private static async Task LaterEndIsShown()
    {
        var clock = new FakeTimeProvider();
        var start = clock.GetUtcNow();
        var late = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => ++calls == 1 ? late.Task
            : Task.FromResult(Busy(10))));
        var provider = Provider(BoundApi(http, clock));
        var slot = PairActivitySlot.Current.Value = new();
        using var stop = new CancellationTokenSource();
        Task Read(string path) =>
            provider.ChildrenAsync(path, stop.Token).ToArrayAsync(stop.Token).AsTask();
        var shorter = Read("/Shorter");
        var longer = Read("/Longer");
        await Host.HostWaits.Until("the longer wait", () => slot.Wait != null);
        Shown(slot, Pause(start.AddSeconds(10), "/Longer"), "one waits");
        using var answer = clock.CreateTimer(_ => late.SetResult(Busy(8)), null,
            TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        clock.AdvanceToNextTimer();
        var due = start.AddSeconds(13);
        await Host.HostWaits.Until("the later end", () => slot.Wait?.RetryAtUtc == due);
        clock.AdvanceToNextTimer();
        Shown(slot, Pause(due, "/Shorter"), "the longer one ended");
        stop.Cancel();
        await Cancelled(shorter);
        await Cancelled(longer);
        Shown(slot, null, "after both");
    }

    // Many reads begin to wait and end together. In a balanced tree of n waits one is found within
    // 2 * log2(n + 1) comparisons, and each wait is put in once and taken out once.
    private static async Task ManyWaitsStayCheap()
    {
        var counted = new List<(int Waits, long Compared, double Allowed)>();
        foreach (var waits in new[] { 64, 128 })
        {
            using var http = new HttpClient(new ReplyWire((_, _) => Task.FromResult(Busy(10))));
            var provider = Provider(BoundApi(http, new FakeTimeProvider()));
            await provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null, default);
            var slot = PairActivitySlot.Current.Value = new();
            long compared = 0;
            var order = slot.DropboxWaits.UnderWay.Comparer;
            slot.DropboxWaits.UnderWay = new(Comparer<(PairActivityInfo, long)>.Create((a, b) =>
            {
                compared++;
                return order.Compare(a, b);
            }));
            using var stop = new CancellationTokenSource();
            var reads = Enumerable.Range(0, waits)
                .Select(i => provider.ReadOneAsync($"/{i}", stop.Token)).ToArray();
            Check.Require(slot.Wait?.ReadPath == "/0" && slot.DropboxWaits.UnderWay.Count == waits,
                $"{slot.DropboxWaits.UnderWay.Count} wait, shown is {slot.Wait}");
            stop.Cancel();
            foreach (var read in reads)
                await Cancelled(read);
            Shown(slot, null, "after all");
            counted.Add((waits, compared, 2 * waits * 2 * Math.Log2(waits + 1)));
        }
        Console.WriteLine("Comparisons: " + string.Join(", ", counted));
        Check.Require(counted.All(run => run.Compared > 0 && run.Compared <= run.Allowed),
            "A wait looks through the others: " + string.Join(", ", counted));
    }

    // Dropbox's pause is shown before the plain retry of another read, and that one again after it.
    private static async Task RetryBehindPause()
    {
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => ++calls == 1
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
            : Task.FromResult(Busy(10))));
        var provider = Provider(BoundApi(http, new FakeTimeProvider()));
        var slot = PairActivitySlot.Current.Value = new();
        using var stopRetry = new CancellationTokenSource();
        using var stopPause = new CancellationTokenSource();
        Task Read(CancellationToken ct) => provider.ChildrenAsync("/Read", ct).ToArrayAsync(ct).AsTask();
        var retry = Read(stopRetry.Token);
        await Host.HostWaits.Until("the retry", () => slot.Wait != null);
        var plain = slot.Wait!;
        var paused = Read(stopPause.Token);
        await Host.HostWaits.Until("the pause", () =>
            slot.Wait?.Kind == PairActivityKind.WaitForDropbox);
        stopPause.Cancel();
        await Cancelled(paused);
        Check.Require(plain.Kind == PairActivityKind.WaitForRetry, $"A failed read waits as {plain}");
        Shown(slot, plain, "the pause is over");
        stopRetry.Cancel();
        await Cancelled(retry);
        Shown(slot, null, "after both");
    }

    // A listing of a first sync that waits for its next try says so, with the sides it reads, instead of the reading.
    private static async Task RetryShowsDuringFirstSyncRead()
    {
        var clock = new FakeTimeProvider();
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => ++calls == 1
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
            : Json("""{"entries":[],"cursor":"end","has_more":false}""")));
        var provider = Provider(BoundApi(http, clock));
        var began = clock.GetUtcNow();
        var slot = PairActivitySlot.Current.Value = new()
        {
            Phase = new(PairActivityKind.Starting),
            Attempt = new(PairActivityKind.Starting, RepairFolder: "Photos", RepairLocalRows: 45, RepairRemoteRows: 12,
                RepairLocalComplete: false, RepairRemoteComplete: false, RepairStartedAtUtc: began, RepairFirstSync: true),
            RemoteReadToken = 1
        };
        using var stop = new CancellationTokenSource();
        Task Read() => provider.ChildrenAsync("/Photos", stop.Token).ToArrayAsync(stop.Token).AsTask();
        var retry = Read();
        await Host.HostWaits.Until("the retry", () => slot.Wait != null);
        var wait = slot.Read()!;
        Check.Require(wait is { Kind: PairActivityKind.WaitForRetry, RetryAtUtc: not null } && wait.RetryAtUtc == slot.Wait!.RetryAtUtc,
            "The Dropbox retry was not the shown wait of the first sync: " + wait);
        var now = wait.RetryAtUtc!.Value.AddSeconds(-3);
        var pair = new SyncShark.Cli.Shared.Api.PairInfo(new("pair", "Example", @"C:\Example", "/Example", "dropbox", "account", new([], []), null, null),
            true, "Acting", 0, null) { CurrentLog = "log", Activity = wait };
        var card = SyncShark.Host.Presentation.HomeActivityCard.Summary(pair, now, "This PC", "PC")!;
        Check.Require(card is { Headline: "Waiting to retry", ProgressText: "Retrying in 3 s",
                Local: { ProgressText: "45 found so far", Source: Side.Local },
                Remote: { ProgressText: "12 found so far", Source: Side.Remote } },
            "Home did not show the wait of the first sync with both sides and its countdown: " + card);
        Check.Require(clock.AdvanceToNextTimer(), "No retry timer");
        await Check.Within("the retried listing", ct => retry.WaitAsync(ct));
        Check.Require(calls == 2 && slot.Wait == null && slot.Read() is { Kind: PairActivityKind.CheckRemote, RepairFirstSync: true },
            "The reading did not return after the wait: " + slot.Read());
        stop.Cancel();
    }

    // One pause of the account holds a listing and a change. The listing is given up, and what still
    // waits is the change, which has no name before its turn.
    private static async Task SendBesideRead()
    {
        var clock = new FakeTimeProvider();
        using var http = new HttpClient(new ReplyWire((_, _) =>
            Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests))));
        var provider = Provider(BoundApi(http, clock));
        await provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null, default);
        var slot = PairActivitySlot.Current.Value = new();
        var due = clock.GetUtcNow() + DispatcherChecks.Named;
        using var stop = new CancellationTokenSource();
        var read = provider.ChildrenAsync("/Read", stop.Token).ToArrayAsync(stop.Token).AsTask();
        Shown(slot, Pause(due, "/Read"), "the listing waits");
        using var end = new CancellationTokenSource();
        var sent = provider.CreateFoldersAsync(["/Sent"], end.Token);
        stop.Cancel();
        await Cancelled(read);
        Shown(slot, Pause(due) with { WriteSide = Side.Remote }, "the change still waits");
        end.Cancel();
        await Arrived("the end of the cancelled change", sent);
        Shown(slot, null, "after both");
    }

    // A part that Dropbox holds up is sent again: that wait is one to send, with the file's name.
    private static async Task RetriedPartSends()
    {
        var clock = new FakeTimeProvider();
        using var http = new HttpClient(new ReplyWire((request, _) =>
            Routes.NameOf(request.RequestUri) == DropboxProtocol.UploadSessionStart
                ? Json("""{"session_id":"s"}""")
                : Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests))));
        var slot = PairActivitySlot.Current.Value = new();
        // Only the length counts: this wire reads no bytes.
        var content = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        content.SetLength(Routes.ContentRequestBytes + 1);
        using var stop = new CancellationTokenSource();
        var upload = Provider(BoundApi(http, clock)).UploadAsync([new(content, "/Large", null,
            new(false, 1, content.Length, DateTime.UnixEpoch.Ticks), "Large", "Large", new())],
            stop.Token);
        await Host.HostWaits.Until("the wait before the next try", () => slot.Wait != null);
        var due = clock.GetUtcNow() + DispatcherChecks.Named;
        Shown(slot, Pause(due, "Large") with { WriteSide = Side.Remote }, "a part waits");
        stop.Cancel();
        Check.Require((await Arrived("the end of the cancelled upload", upload)).Single()
            == WriteResult.Cancelled, "The cancelled upload has another end");
        Shown(slot, null, "after the upload");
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
            WriteSide: Side.Remote, RetryAtUtc: not null, ReadPath: "/Pair/Waiting" },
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
