using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Massdex.SyncShark.Engine.Dropbox;
using Massdex.SyncShark.Engine.Tests.TestDoubles;

namespace Massdex.SyncShark.Engine.Tests.Dropbox;

/// <summary>A stated too_many_requests wait pauses that route: calls inside it are held unsent until it ends, then sent.</summary>
public static class RoutePauseChecks
{
    private const string Paused = DropboxProtocol.GetMetadata;
    private const string Other = DropboxProtocol.ListFolder;

    public static async Task RunAsync()
    {
        await HeldUnsentAsync();
        await LaterShorterAsync();
        await WriteContentionOpensNoPauseAsync();
        await ReasonlessDoesNotPauseAsync("");
        await ReasonlessDoesNotPauseAsync("not json");
        await ReasonlessDoesNotPauseAsync("{}");
        await ReasonedPausesAsync($$"""{"error_summary":"{{DropboxProtocol.TooManyRequests}}/.."}""");
        await ReasonedPausesAsync($$$$"""{"error":{"reason":{".tag":"{{{{DropboxProtocol.TooManyRequests}}}}"}}}""");
        // One readable record of the reason is enough when the other cannot be read.
        await ReasonedPausesAsync($$$$"""{"error_summary":"\uD800","error":{"reason":{".tag":"{{{{DropboxProtocol.TooManyRequests}}}}"}}}""");
        await ReasonedPausesAsync($$$$"""{"error_summary":"{{{{DropboxProtocol.TooManyRequests}}}}/..","error":{"reason":{".tag":"\uD800"}}}""");
        await BeyondDeltaHeaderAsync(false);
        await BeyondDeltaHeaderAsync(true);
        await DispatcherHeldAsync();
        await StagingHeldAsync();
        await PausedWhileQueuedAsync();
        await LongpollAsync();
    }

    // The real fixture Dropbox sends for too_many_requests.
    private static string Body(string reason, long seconds) =>
        $$$"""{"error_summary":"{{{reason}}}/..","error":{"reason":{".tag":"{{{reason}}}"},"retry_after":{{{seconds}}}}}""";

    private static HttpResponseMessage Refusal(string reason, long seconds)
    {
        var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(Body(reason, seconds), Encoding.UTF8, "application/json") };
        reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return reply;
    }

    private static HttpResponseMessage Ok(string body = "{}") => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static (HeldWire Wire, FakeTimeProvider Clock, DropboxApi Api) Create() => Create(_ => ValueTask.FromResult<string?>("token"));

    private static (HeldWire Wire, FakeTimeProvider Clock, DropboxApi Api) Create(Func<CancellationToken, ValueTask<string?>> token)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var settings = SettingsParser.Load() with { InitialLimiterLevel = 2 };
        var wire = new HeldWire();
        var host = new DropboxApi(new HttpClient(wire) { Timeout = Timeout.InfiniteTimeSpan }, clock, settings, _ => { });
        return (wire, clock, host.CreateAccountScope("acct-a", token, "root"));
    }

    private static async Task Call(DropboxApi api, string route) => (await api.CallJsonAsync(route, "{}", default)).Dispose();

    private static async Task<ItemFailedException> Refused(Task call)
    {
        try { await call; }
        catch (ItemFailedException error) { return error; }
        throw new InvalidDataException("call was not refused");
    }

    // The due time of the hold a paused call waits on, or null when the call finished first (answered without waiting).
    private static async Task<TimeSpan?> HoldOf(FakeTimeProvider clock, Task call) =>
        await Task.WhenAny(call, clock.Registered) == call ? null : await clock.Registered;

    // A call inside the pause is held unsent for exactly the remaining wait, then goes to Dropbox.
    private static async Task Held(HeldWire wire, FakeTimeProvider clock, Task call, int sent, TimeSpan left, string what)
    {
        Check.Require(await HoldOf(clock, call) == left && wire.Count == sent, what + ": a paused call was not held unsent for the remaining wait");
        clock.ElapseScheduledDelay();
        await wire.Arrivals(sent + 1);
    }

    // Fails on base (cc4eff812): there the paused call is answered at once with a local 429 instead of being held.
    private static async Task HeldUnsentAsync()
    {
        var (wire, clock, api) = Create();
        var first = Call(api, Paused);
        await wire.Arrivals(1);
        var second = Call(api, Paused); // in flight when the pause opens
        await wire.Arrivals(2);
        await wire.Reply(0, Refusal(DropboxProtocol.TooManyRequests, 10));
        await Refused(first);
        var held = Call(api, Paused);
        Check.Require(await HoldOf(clock, held) == TimeSpan.FromSeconds(10) && wire.Count == 2, "a paused call was answered instead of held");
        // A later, longer stated end extends the pause while the call is held.
        await wire.Reply(1, Refusal(DropboxProtocol.TooManyRequests, 300));
        await Refused(second);

        // Other routes keep sending.
        var other = Call(api, Other);
        await wire.Reply(2, Ok());
        await other;

        // At the first stated end the held call waits the rest of the extended pause, then is sent and completes.
        clock.ElapseScheduledDelay();
        await Held(wire, clock, held, 3, TimeSpan.FromSeconds(290), "extended");
        await wire.Reply(3, Ok());
        await held;
    }

    private static async Task LaterShorterAsync()
    {
        var (wire, clock, api) = Create();
        var first = Call(api, Paused);
        await wire.Arrivals(1);
        var second = Call(api, Paused);
        await wire.Reply(0, Refusal(DropboxProtocol.TooManyRequests, 300));
        await Refused(first);
        await wire.Reply(1, Refusal(DropboxProtocol.TooManyRequests, 10));
        await Refused(second);
        // A raw caller is held the whole remaining wait too, then sent.
        var third = api.SendAsync(new HttpRequestMessage(HttpMethod.Post, Routes.Endpoint(Paused)), default);
        await Held(wire, clock, third, 2, TimeSpan.FromSeconds(300), "later shorter");
        await wire.Reply(2, Ok());
        (await third).Dispose();
    }

    // Write contention never pauses, whether its wait is in the header and body or the header alone (summary-only body).
    private static async Task WriteContentionOpensNoPauseAsync()
    {
        var (wire, _, api) = Create();
        var summaryOnly = Refusal(DropboxProtocol.TooManyWriteOperations, 300);
        summaryOnly.Content = new StringContent($$"""{"error_summary":"{{DropboxProtocol.TooManyWriteOperations}}/.."}""");
        // Contradictory: the summary names too_many_requests but the structured reason is write contention.
        var mixed = Refusal(DropboxProtocol.TooManyWriteOperations, 300);
        mixed.Content = new StringContent($$$"""{"error_summary":"{{{DropboxProtocol.TooManyRequests}}}/..","error":{"reason":{".tag":"{{{DropboxProtocol.TooManyWriteOperations}}}"},"retry_after":300}}""");
        var index = 0;
        foreach (var refusal in new[] { Refusal(DropboxProtocol.TooManyWriteOperations, 7), summaryOnly, mixed })
        {
            var first = Call(api, Paused);
            await wire.Reply(index++, refusal);
            Check.Require((await Refused(first)).Cause == TextKey.WaitTooManyWrites, "fixture is not write contention");
        }
        var next = Call(api, Paused);
        Check.Require(await wire.Settled(next, 4) == 4, "too_many_write_operations paused the route");
        await wire.Reply(3, Ok());
        await next;
    }

    // A stated wait beyond .NET's delta header (body retry_after, or an HTTP-date header) is held whole, in Task.Delay's
    // largest steps, and never sent.
    private static async Task BeyondDeltaHeaderAsync(bool date)
    {
        var (wire, clock, api) = Create();
        var seconds = (long)int.MaxValue + 1;
        const string reason = DropboxProtocol.TooManyRequests;
        var refusal = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(date
            ? $$$$"""{"error_summary":"{{{{reason}}}}/..","error":{"reason":{".tag":"{{{{reason}}}}"}}}""" : Body(reason, seconds)) };
        if (date) refusal.Headers.RetryAfter = new RetryConditionHeaderValue(clock.GetUtcNow() + TimeSpan.FromSeconds(seconds));
        var first = Call(api, Paused);
        await wire.Reply(0, refusal);
        var real = await Refused(first);
        Check.Require(real.ProviderWait == TimeSpan.FromSeconds(seconds), "beyond-delta fixture lost its stated wait");
        using var stop = new CancellationTokenSource();
        var next = api.CallJsonAsync(Paused, "{}", stop.Token);
        Check.Require(await HoldOf(clock, next) == TimeSpan.FromMilliseconds(uint.MaxValue - 1) && wire.Count == 1,
            date ? "date beyond delta was not held" : "body beyond delta was not held");
        stop.Cancel();
        try { (await next).Dispose(); } catch (OperationCanceledException) { }
        Check.Require(wire.Count == 1, "a pause beyond the delta header reached Dropbox");
    }

    // A write through the dispatcher is held inside its route's pause. Stopped there it was never sent, so it ends cancelled,
    // not with an unknown outcome to keep; otherwise it is sent when the pause ends and settles from its receipt.
    // Fails on 78e0e21e2: there the stopped write ends as an unknown-outcome failure.
    private static async Task DispatcherHeldAsync()
    {
        var (wire, clock, api) = Create();
        using var store = new InMemoryStateStore();
        var dispatcher = new Dispatcher(api, store);
        var pair = Scenarios.ItemChecks.Pair();
        pair = pair with { Roots = new(pair.LocalRoot, pair.DropboxRoot, pair.ConnectionId, new(1, 1, null), new("account", "namespace", "home", "id:root")) };
        var member = new JobMember("id:selected", "item", null);
        Task<(AcceptedJob? Accepted, JobReply MemberReply)> Submit(CancellationToken ct) =>
            dispatcher.SubmitAsync(pair, DropboxProtocol.Delete, member, "rev", false, null, ct);
        var first = Submit(default);
        await wire.Reply(0, Refusal(DropboxProtocol.TooManyRequests, 300));
        await Refused(first);
        using (var stop = new CancellationTokenSource())
        {
            var stopped = Submit(stop.Token);
            Check.Require(await HoldOf(clock, stopped) == TimeSpan.FromSeconds(300), "dispatcher: a paused write was not held");
            stop.Cancel();
            try { await stopped; throw new InvalidDataException("a stopped held write completed"); }
            catch (OperationCanceledException) { }
            Check.Require(wire.Count == 1, "dispatcher: a stopped held write reached Dropbox");
        }
        var sent = Submit(default);
        await Held(wire, clock, sent, 1, TimeSpan.FromSeconds(300), "dispatcher");
        var path = pair.DropboxRoot + "/item";
        var metadata = new Dictionary<string, string> { [".tag"] = "folder", ["id"] = member.Id!, ["name"] = "item", ["path_display"] = path, ["path_lower"] = path.ToLowerInvariant() };
        await wire.Reply(1, Ok(System.Text.Json.JsonSerializer.Serialize(new { metadata })));
        Check.Require((await sent).MemberReply is JobReply.Terminal { Members.Count: 1 } reply && reply.Members[0].Entry?.Id == member.Id,
            "dispatcher: a released write did not settle from its receipt");
    }

    // A session slice is held inside its route's pause, then sent, like every other caller.
    private static async Task StagingHeldAsync()
    {
        var (wire, clock, api) = Create();
        var source = Scenarios.ItemChecks.File(Side.Local, "item", 42, "source");
        Task Stage() { var bytes = new MemoryStream([42]); return new UploadContent().StageAsync(api, source.Path, bytes, source, source with { IsFolder = true }, default); }
        var first = Stage();
        await wire.Reply(0, Refusal(DropboxProtocol.TooManyRequests, 300));
        await Refused(first);
        var staged = new UploadContent().StageAsync(api, source.Path, new MemoryStream([42]), source, source with { IsFolder = true }, default);
        await Held(wire, clock, staged, 1, TimeSpan.FromSeconds(300), "staging");
        await wire.Reply(1, Ok("""{"session_id":"session"}"""));
        Check.Require((await staged).SessionId == "session", "staging: a released slice did not complete");
    }

    // A 429 that names no reason is not confirmed to bind its route: Dropbox kept answering get_metadata inside such
    // 300 s waits. Its caller gets the stated wait and logs "429 -"; every other caller still reaches Dropbox.
    private static async Task ReasonlessDoesNotPauseAsync(string body)
    {
        var (wire, _, api) = Create();
        var reasonless = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(body) };
        reasonless.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(300));
        var first = Call(api, Paused);
        await wire.Reply(0, reasonless);
        var real = await Refused(first);
        Check.Require(real.Disposition == FailureDisposition.TemporaryNoEffect && real.ProviderWait == TimeSpan.FromSeconds(300) &&
            real.Provider == DropboxErrors.Fact(Paused, HttpStatusCode.TooManyRequests, null),
            "a reasonless 429 lost its caller's wait or its provider fact");
        var next = Call(api, Paused);
        Check.Require(await wire.Settled(next, 2) == 2, "a reasonless 429 paused other callers of its route");
        await wire.Reply(1, Ok());
        await next;
    }

    // Either record of the reason Dropbox gives (error_summary tag or error.reason tag) confirms the route pause.
    private static async Task ReasonedPausesAsync(string body)
    {
        var (wire, clock, api) = Create();
        var reasoned = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(body) };
        reasoned.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(300));
        var first = Call(api, Paused);
        await wire.Reply(0, reasoned);
        await Refused(first);
        var next = Call(api, Paused);
        await Held(wire, clock, next, 1, TimeSpan.FromSeconds(300), "reasoned");
        await wire.Reply(1, Ok());
        await next;
    }

    // A call that passed the first check and queued for a slot rechecks after admission, gives the slot back and is held.
    // When the pause ends it binds again: a token that aged during the wait is refreshed and the path root is not repeated.
    // Fails on 78e0e21e2: there the resumed call is sent with the token it bound before the pause.
    private static async Task PausedWhileQueuedAsync()
    {
        var token = "old";
        var (wire, clock, api) = Create(_ => ValueTask.FromResult<string?>(token));
        var holder = Call(api, Other);
        await wire.Arrivals(1);
        var refused = Call(api, Paused);
        await wire.Arrivals(2);
        var next = Call(api, Other); // queued first
        var queued = Call(api, Paused);
        await wire.Reply(1, Refusal(DropboxProtocol.TooManyRequests, 300)); // the busy period also halves the level to one
        await Refused(refused);
        await wire.Reply(0, Ok());
        await holder;
        await wire.Reply(2, Ok());
        await next;
        token = "new";
        await Held(wire, clock, queued, 3, TimeSpan.FromSeconds(300), "queued");
        Check.Require(wire.Binding(2) == ("old", 1) && wire.Binding(3) == ("new", 1), "a resumed call kept its old token or repeated its path root");
        await wire.Reply(3, Ok());
        await queued;
    }

    // Longpoll carries the same route pause. Stop releases a held poll unsent; otherwise it is sent when the pause ends with its
    // whole reply allowance (480 s requested poll + 90 s client margin), and completes.
    // Fails on 78e0e21e2: there the allowance timer starts before the hold, so none is armed at the send.
    private static async Task LongpollAsync()
    {
        var (wire, clock, api) = Create();
        var first = api.LongpollAsync("a", default);
        await wire.Reply(0, Refusal(DropboxProtocol.TooManyRequests, 300));
        await Refused(first);
        using (var stop = new CancellationTokenSource())
        {
            var stopped = api.LongpollAsync("b", stop.Token);
            Check.Require(clock.ScheduledDelay == TimeSpan.FromSeconds(300) && wire.Count == 1, "a paused longpoll was not held");
            stop.Cancel();
            try { await stopped; throw new InvalidDataException("a stopped held longpoll completed"); }
            catch (OperationCanceledException) { }
            Check.Require(wire.Count == 1, "a stopped held longpoll reached Dropbox");
        }
        var held = api.LongpollAsync("c", default);
        Check.Require(clock.ScheduledDelay == TimeSpan.FromSeconds(300) && wire.Count == 1, "a paused longpoll was not held");
        clock.ElapseScheduledDelay();
        await wire.Arrivals(2);
        Check.Require(clock.ScheduledDelay == TimeSpan.FromSeconds(480 + 90), "a held longpoll's reply allowance started before it was sent");
        await wire.Reply(1, Ok("""{"changes":false}"""));
        Check.Require(await held is (false, null), "a released longpoll did not complete");
    }

    private sealed class HeldWire : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly List<TaskCompletionSource<HttpResponseMessage>> _calls = [];
        private readonly List<(string? Token, int Roots)> _bindings = [];
        private TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int Count { get { lock (_gate) return _calls.Count; } }

        // Sends the body as a transport does, then waits for the check's reply.
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is not null) await request.Content.CopyToAsync(Stream.Null, ct);
            var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var roots = request.Headers.TryGetValues(DropboxProtocol.PathRootHeader, out var values) ? values.Count() : 0;
            TaskCompletionSource arrived;
            lock (_gate)
            {
                _calls.Add(reply); _bindings.Add((request.Headers.Authorization?.Parameter, roots));
                arrived = _arrived; _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            arrived.TrySetResult();
            return await reply.Task.WaitAsync(ct);
        }

        internal (string? Token, int Roots) Binding(int index) { lock (_gate) return _bindings[index]; }

        private Task Next() { lock (_gate) return _arrived.Task; }

        internal async Task Arrivals(int count)
        {
            while (true)
            {
                var next = Next();
                if (Count >= count) return;
                await next;
            }
        }

        // The wire count once the call either made it <paramref name="sent"/> or finished.
        internal async Task<int> Settled(Task call, int sent)
        {
            while (true)
            {
                var next = Next();
                if (Count >= sent || call.IsCompleted) return Count;
                await Task.WhenAny(next, call);
            }
        }

        internal async Task Reply(int index, HttpResponseMessage response)
        {
            await Arrivals(index + 1);
            TaskCompletionSource<HttpResponseMessage> call;
            lock (_gate) call = _calls[index];
            call.SetResult(response);
        }
    }
}
