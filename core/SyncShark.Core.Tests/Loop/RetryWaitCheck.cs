using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A pressed Retry ends the wait of a pair and of the drive reader, and the waits start again from the shortest step. The clock stands: a try that comes without it is the press's.</summary>
internal static class RetryWaitCheck
{
    private static readonly EngineSettings Settings = SettingsParser.Load();
    // The longest that the first step can be; the second one is longer at its shortest.
    private static readonly TimeSpan FirstStep = Settings.Backoff.RetryDelay(1, () => 1);

    public static Task Run() => Check.All([new(nameof(Presses), Presses), new(nameof(WaitOfThePair), WaitOfThePair), new(nameof(WaitOfTheDriveReader), WaitOfTheDriveReader)]);

    private static async Task Presses()
    {
        var clock = new FakeTimeProvider(); var wait = new RetryWait(); var asked = new List<int>();
        Task Wait() => wait.WaitAsync(failures => { asked.Add(failures); return TimeSpan.FromSeconds(failures); }, clock, default);
        Check.Require(Wait().IsCompletedSuccessfully && asked.Count == 0, "Waited without a failure");
        for (var failure = 0; failure < 3; failure++) wait.Failed();
        var pressed = Wait();
        Check.Require(!pressed.IsCompleted, "Three failures did not wait");
        wait.Restart();
        await Host.HostWaits.Comes("the press ended the wait", pressed);
        Check.Require(Wait().IsCompletedSuccessfully, "The press left failures to wait for"); // Between the count and the wait, a press leaves nothing to wait for.
        wait.Failed();
        var next = Wait();
        Check.Require(!next.IsCompleted && asked.SequenceEqual([3, 1]), "The press before it shortened the next wait, or it was not the shortest: " + string.Join(", ", asked));
        Check.Require(clock.AdvanceToNextTimer(), "The wait set no time");
        await Host.HostWaits.Comes("the shortest wait ended", next);
        wait.Failed(); wait.Restart(); wait.Failed();
        var early = Wait();
        Check.Require(!early.IsCompleted && asked[^1] == 1, "A press before the failure is no try at once, but the shortest wait");
        Check.Require(clock.AdvanceToNextTimer(), "The wait after the press set no time");
        await Host.HostWaits.Comes("the wait after the press ended", early);
        wait.Succeeded(); wait.Failed();
        var renewed = Wait();
        Check.Require(!renewed.IsCompleted && asked[^1] == 1, "After a success the next failure waited for this many: " + asked[^1]);
        Check.Require(clock.AdvanceToNextTimer(), "The wait after the success set no time");
        await Host.HostWaits.Comes("the wait after the success ended", renewed);
        using var stop = new CancellationTokenSource(); wait.Failed();
        var stopped = wait.WaitAsync(_ => TimeSpan.FromSeconds(1), clock, stop.Token);
        stop.Cancel();
        try { await Host.HostWaits.Comes("the stopped wait ended", stopped); throw new InvalidDataException("A stopped wait ended as if its time had passed"); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private static async Task WaitOfThePair()
    {
        var clock = new Waits(); using var pc = new Convergence.PcUser(clock.Time); var (pair, _) = await RepairChecks.Bound(pc, clock.Time);
        await using var db = await RepairChecks.Stored(pc, pair, clock.Time); var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        var tries = 0;
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => { Interlocked.Increment(ref tries); throw new IOException("offline"); }, Settings, log, clock);
        using var stop = new CancellationTokenSource(); var running = Task.Run(() => loop.RunAsync(stop.Token));
        try { await Restarts(clock, () => tries, loop.Signal, () => loop.Retry([]), running); }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    // Two pairs on one drive: the press of one ends the wait of both.
    private static async Task WaitOfTheDriveReader()
    {
        var clock = new Waits(); using var pc = new Convergence.PcUser(clock.Time); var (pair, _) = await RepairChecks.Bound(pc, clock.Time);
        await using var db = await RepairChecks.Stored(pc, pair, clock.Time);
        var other = pair with { Id = "other", LocalRoot = Directory.CreateDirectory(pc.At("other")).FullName, RemoteRoot = "/Other" };
        clock.Time.AdvanceSave(); await db.Pairs.AddAsync(other, default);
        var journal = new Refused(); var head = new JournalPosition(1, 10);
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, new RepairChecks.Log(), journal, Settings with { Clock = clock });
        Task Attach(PairDef each) => volume.AttachAsync(each, () => new(each, DriveType.Fixed), new(1, 5), () => { }, (cause, _) => throw new InvalidDataException(cause), default);
        await Attach(pair); await Attach(other);
        using var stop = new CancellationTokenSource(); var running = volume.RunAsync(stop.Token);
        try
        {
            await Restarts(clock, () => journal.Reads, () => Attach(pair).GetAwaiter().GetResult(), volume.TryNow, running);
            journal.End = head;
            volume.TryNow();
            await RepairChecks.Until("both pairs were read", running, running, default, () => volume.CaughtUp(pair.Id, head) && volume.CaughtUp(other.Id, head));
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    // Three failures; another signal moves nothing, and the press gives one more try and then the shortest wait, all while the clock stands.
    private static async Task Restarts(Waits clock, Func<int> tries, Action other, Action press, Task running)
    {
        for (var failure = 1; failure <= 3; failure++)
        {
            await RepairChecks.Until($"wait {failure} began", running, running, default, () => clock.Begun == failure);
            if (failure < 3) clock.Time.AdvanceToNextTimer();
        }
        Check.Require(tries() == 3 && clock.Last > FirstStep, $"{tries()} tries before a wait of {clock.Last}");
        other();
        Check.Require(clock.Begun == 3 && tries() == 3, "Another signal ended the wait");
        press();
        await RepairChecks.Until("the wait after the press began", running, running, default, () => clock.Begun == 4);
        Check.Require(tries() == 4 && clock.Last <= FirstStep, $"{tries()} tries after the press, then a wait of {clock.Last}");
    }

    /// <summary>A clock that stands and tells how many waits began and how long the last one is.</summary>
    private sealed class Waits : TimeProvider
    {
        internal readonly FakeTimeProvider Time = new();
        private int begun;
        internal int Begun => Volatile.Read(ref begun);
        internal TimeSpan Last { get; private set; }
        public override DateTimeOffset GetUtcNow() => Time.GetUtcNow();
        public override long GetTimestamp() => Time.GetTimestamp();
        public override long TimestampFrequency => Time.TimestampFrequency;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = Time.CreateTimer(callback, state, dueTime, period);
            Last = dueTime; Interlocked.Increment(ref begun);
            return timer;
        }
    }

    /// <summary>A change journal that cannot be read until it has an end.</summary>
    private sealed class Refused : IVolumeJournal
    {
        internal int Reads;
        internal volatile JournalPosition? End;
        public (ulong First, JournalPosition Tail) Retained(string root)
        {
            Interlocked.Increment(ref Reads);
            return (0, End ?? throw new IOException("the journal cannot be read"));
        }
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
        {
            if (end == null) await Task.Delay(Timeout.Infinite, ct);
            return new(NtfsUsnPageStatus.Complete, end!.NextUsn, null, []);
        }
    }
}
