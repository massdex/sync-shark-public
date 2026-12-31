using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class TimedPauseChecks
{
    public static Task Run() => Check.All(
        new(nameof(Deadline), Deadline),
        new(nameof(DeadlineAcrossRestart), DeadlineAcrossRestart),
        new(nameof(DiskFullAtDeadline), DiskFullAtDeadline),
        new(nameof(DeadlineNotSaved), DeadlineNotSaved),
        new("A new pause by the app during the wait", () => NewPauseDuringTheWait(byTheApp: true)),
        new("A new pause in the records during the wait", () => NewPauseDuringTheWait(byTheApp: false)),
        new(nameof(FailedResumeAll), FailedResumeAll),
        new("A pause that took effect with an error", () => TookEffect(paused: true)),
        new("A resume that took effect with an error", () => TookEffect(paused: false)),
        new("A resume of all pairs that took effect with an error", () => TookEffect(paused: false, all: true)),
        new(nameof(TimedPauseTookEffect), TimedPauseTookEffect),
        new(nameof(TimedPauseResumed), TimedPauseResumed),
        new(nameof(AnotherTimeTookEffect), AnotherTimeTookEffect),
        new(nameof(EndTookEffect), EndTookEffect),
        new(nameof(TimedPausesResumed), TimedPausesResumed),
        new(nameof(TimedPauseUndone), TimedPauseUndone),
        new(nameof(TimedPauseUnread), TimedPauseUnread));

    // The statement that saves a pair's row, and with it the time of a pause.
    private const string SaveRow = "UPDATE pair SET state_json=CASE WHEN coalesce";

    // Two pairs on a host whose clock moves only when the check moves it.
    private sealed class Paused(HostContractChecks.Fixture f, FakeTimeProvider clock, string a, string b) : IAsyncDisposable
    {
        internal FakeTimeProvider Clock => clock;
        internal SyncShark.Host.Host Host => f.Host;
        internal DateTimeOffset Tomorrow => Clock.GetUtcNow().AddDays(1);
        internal PairDef A => Host.Store!.Pairs.Find(a)!;
        internal PairDef B => Host.Store!.Pairs.Find(b)!;
        internal string SettingsPath => Path.Combine(f.Folder.FullName, ResourceNames.SettingsFile);
        internal string SettingsStage => SettingsPath + ".new";
        internal bool Runs(PairDef pair) => Host.Progress(pair.Id) != null;

        internal static async Task<Paused> Open()
        {
            var clock = new FakeTimeProvider();
            var f = new HostContractChecks.Fixture(clock: clock); await f.Start();
            return new(f, clock, (await f.AddPaused("A")).Id, (await f.AddPaused("B")).Id);
        }

        internal Task Restart() => f.Restart();
        internal Task Say(params string[] command) => f.Call(0, command);
        internal bool WaitsUntil(DateTimeOffset due) => Clock.AdvanceToNextTimer() && Clock.GetUtcNow() == due;

        // Whether any wait for this time is left, also behind the timers of a running pair that come earlier.
        internal bool StillWaitsUntil(DateTimeOffset due)
        {
            while (Clock.GetUtcNow() < due && Clock.AdvanceToNextTimer()) { }
            return Clock.GetUtcNow() == due;
        }

        // Every start of a pair opens a log of its own, and a run that was ended has written its log.
        internal string[] Logs(PairDef pair) => [.. new LogFiles().Retained(f.LogFolder, pair.Id).Select(log => log.Id)];

        internal async Task PauseUntil(DateTimeOffset due)
        {
            var reply = await new HostApi(Host, f.Commands).Call("pair.setPaused", new SetPaused(true, A.Id, due));
            Check.Require(reply.IsOk(), $"The pause was answered with {reply.Status}: {reply.Reason}");
        }

        // The pair as it is saved, its run and what a screen shows say the same.
        internal async Task Agrees(PairDef pair, DateTimeOffset? due)
        {
            var info = await new PairReads(Host).Info(pair, false, default);
            var word = PairStateMapper.Word(info);
            Check.Require(pair.Rules.Paused == (due != null) && pair.Rules.ResumeAt == due && info.Running == (due == null)
                && word == ClientText.Get(ClientKey.PausedState) == (due != null),
                $"{pair.Name}: saved as paused {pair.Rules.Paused} until {pair.Rules.ResumeAt}, runs {info.Running}, shown as {word}");
        }

        // Only A's pause ends; B stays paused for an indefinite time.
        internal async Task AResumes()
        {
            await HostWaits.Until(Host, "A's pause ended", () => Runs(A));
            Check.Require(A.Rules is { Paused: false, ResumeAt: null } && !Runs(B), "Expiry did not clear only the due pause");
        }

        public ValueTask DisposeAsync() => f.DisposeAsync();
    }

    private static async Task Deadline()
    {
        await using var p = await Paused.Open(); var due = p.Tomorrow;
        await p.Host.Pause(null, true, default, due);
        Check.Require((await p.Host.List(default)).All(pair => pair.Rules is { Paused: true } && pair.Rules.ResumeAt == due), "Pause All did not save both deadlines");
        await p.Host.Pause(p.B, true, default);
        Check.Require(!p.Runs(p.A) && p.Clock.AdvanceToNextTimer() && p.Clock.GetUtcNow() == due, "The pause was not waiting for its deadline");
        await p.AResumes();
        // A deadline that has passed when it is set still waits for the change in progress.
        await Check.Within("the host's gate was free", ct => p.Host.Gate.WaitAsync(ct));
        try { await p.Host.Pause(p.A, true, default, p.Clock.GetUtcNow()); }
        finally { p.Host.Gate.Release(); }
        await p.AResumes();
        await p.Host.Pause(null, false, default);
        Check.Require(p.Runs(p.B), "Resume All left an individually paused pair stopped");
    }

    private static async Task DeadlineAcrossRestart()
    {
        await using var p = await Paused.Open(); var due = p.Tomorrow;
        await p.Host.Pause(p.A, true, default, due);
        await p.Restart();
        Check.Require(!p.Runs(p.A) && p.A.Rules.ResumeAt == due && p.B.Rules is { Paused: true, ResumeAt: null }, "Restart lost a pause or gave the indefinite one a deadline");
        Check.Require(p.Clock.AdvanceToNextTimer(), "Restart did not wait for the saved deadline");
        await p.AResumes();
        // A deadline that passed while the host was down.
        await p.Host.Store!.Pairs.SetPausedAsync([p.A.Id], true, default, p.Clock.GetUtcNow());
        await p.Restart();
        await p.AResumes();
    }

    // While the end of the pause cannot be saved the pair stays paused with its time, and each try waits and says why in one line. All pairs are
    // paused, so nothing else runs that could tell that the save goes through again.
    private static async Task DeadlineNotSaved()
    {
        await using var p = await Paused.Open(); var due = p.Tomorrow;
        var lines = await EndRefused(p, due);
        for (var tries = 1; tries <= 3; tries++)
        {
            await HostWaits.Until($"refused try {tries} was logged", () => lines.Count >= tries);
            Check.Require(lines.Count == tries, $"{lines.Count} lines after {tries} tries: " + string.Join(" | ", lines));
            Check.Require(p.A.Rules is { Paused: true } && p.A.Rules.ResumeAt == due && !p.Runs(p.A) && !p.Runs(p.B), "A failed save ended the pause or lost its time");
            if (tries == 3) Accept(p);
            var refused = p.Clock.GetUtcNow();
            await HostWaits.Until("the next try had a wait", () => p.Clock.AdvanceToNextTimer() || lines.Count > tries);
            Check.Require(p.Clock.GetUtcNow() > refused, $"Try {tries + 1} came without a wait");
        }
        await p.AResumes();
    }

    // The old end does not touch a new pause: a change by the app ends its wait, and any other change is told by the time in the records.
    private static async Task NewPauseDuringTheWait(bool byTheApp)
    {
        await using var p = await Paused.Open(); var later = p.Tomorrow.AddDays(1);
        var lines = await EndRefused(p, p.Tomorrow);
        await HostWaits.Until("the refused try was logged", () => !lines.IsEmpty);
        Accept(p);
        if (byTheApp)
        {
            await Check.Within("the host's gate was free during the wait", ct => p.Host.Gate.WaitAsync(ct));
            try { await p.Host.Pause(p.A, true, default, later); }
            finally { p.Host.Gate.Release(); }
            Check.Require(p.Clock.AdvanceToNextTimer() && p.Clock.GetUtcNow() == later, "The wait of the old pause went on beside the new one");
            await p.AResumes();
            return;
        }
        await p.Host.Store!.Pairs.SetPausedAsync([p.A.Id], true, default, later);
        var asked = 0;
        await Harness.SqlTrace.TraceOpened(_ => Interlocked.Increment(ref asked), async () =>
        {
            await HostWaits.Until("the next try had a wait", p.Clock.AdvanceToNextTimer);
            await HostWaits.Until("the next try asked the records", () => Volatile.Read(ref asked) != 0);
            await Check.Within("that try was over", ct => p.Host.Gate.WaitAsync(ct)); // It asks under the gate.
            p.Host.Gate.Release();
        });
        Check.Require(p.A.Rules is { Paused: true } && p.A.Rules.ResumeAt == later && !p.Runs(p.A), "The old end ended the new pause");
    }

    // A's pause has reached its time, and the store refuses to save its end. Gives the lines that its tries log.
    private static async Task<System.Collections.Concurrent.ConcurrentQueue<string>> EndRefused(Paused p, DateTimeOffset due)
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        SyncShark.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Enqueue);
        await p.Host.Pause(p.A, true, default, due); lines.Clear();
        Store.SettingsFileChecks.Raw(p.Host.Store!, "CREATE TRIGGER full BEFORE UPDATE ON pair BEGIN SELECT RAISE(ABORT,'full'); END");
        Check.Require(p.Clock.AdvanceToNextTimer() && p.Clock.GetUtcNow() == due, "The pause was not waiting for its deadline");
        return lines;
    }

    private static void Accept(Paused p) => Store.SettingsFileChecks.Raw(p.Host.Store!, "DROP TRIGGER full");

    private static async Task DiskFullAtDeadline()
    {
        await using var p = await Paused.Open();
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        SyncShark.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Enqueue);
        await p.Host.Pause(p.A, true, default, p.Tomorrow);
        Store.SettingsFileChecks.Raw(p.Host.Store!, Store.FullDiskChecks.FillAtCommit("UPDATE OF state_json ON pair"));
        lines.Clear();
        var before = p.Host.Changes.Generation;
        await Store.FullDiskChecks.WithoutGrowth(async () => {
            Check.Require(p.Clock.AdvanceToNextTimer(), "No timed pause");
            await HostWaits.Until("the failure was logged", () => !lines.IsEmpty);
        });
        var reads = new PairReads(p.Host);
        var full = await reads.Info(p.A, false, default);
        var light = await reads.Info(p.A, true, default);
        foreach (var row in new[] { full, light, PairStatusUpdates.MergeLive([full], new Dictionary<string, PairLiveStatus>()).Single(),
            PairStatusUpdates.MergeLight([full], [light]).Single() })
            Check.Require(row is { Running: false, Phase: nameof(PairPhase.DiskFull), Definition.Rules.Paused: true } &&
                PairStateMapper.Word(row) == ClientText.Get(ClientKey.WaitingForDiskSpace), "Missing reason for the overdue pause");
        Check.Require(p.Host.Changes.Generation > before && (await reads.Info(p.B, true, default)).Phase == null, "No wake or wrong pair");
        Store.SettingsFileChecks.Raw(p.Host.Store!, "DROP TRIGGER fill");
        await HostWaits.Until("the next try", p.Clock.AdvanceToNextTimer);
        await p.AResumes();
        Check.Require((await reads.Info(p.A, false, default)).Phase != nameof(PairPhase.DiskFull), "Resume retained the disk wait");
    }

    private static async Task FailedResumeAll()
    {
        await using var p = await Paused.Open(); var due = p.Tomorrow;
        await p.Host.Pause(p.A, true, default, due);
        var blocked = Directory.CreateDirectory(p.SettingsStage);
        try { await p.Host.Pause(null, false, default); throw new InvalidOperationException("Resume All unexpectedly succeeded"); }
        catch (ItemFailedException e) when (e.Cause == TextKey.SettingsSaveFailed) { }
        Check.Require(p.A.Rules.ResumeAt == due && p.B.Rules is { Paused: true, ResumeAt: null } && !p.Runs(p.A) && !p.Runs(p.B),
            "Failed Resume All changed a deadline or launched a runner");
        blocked.Delete(); await p.Restart();
        Check.Require((await p.Host.List(default)).All(pair => pair.Rules.Paused), "Shutdown or startup retried Resume All");
        await p.Host.Pause(null, false, default);
        Check.Require(p.Runs(p.A) && p.Runs(p.B), "Explicit Resume All did not launch both pairs");
    }

    // The answer is good, and the pair, the file, the row and the memory agree.
    private static async Task TookEffect(bool paused, bool all = false)
    {
        await using var p = await Paused.Open();
        if (paused) await p.Say("resume", "--pair", p.A.Id);
        string[] command = [paused ? "pause" : "resume", .. all ? Array.Empty<string>() : ["--pair", p.A.Id]];
        await Harness.SqlTrace.LoseAnswer(() => p.Say(command));
        var file = SettingsFile.Read(p.SettingsPath)!;
        using var c = p.Host.Store!.Connect();
        Check.Require((string?)c.Scalar(SqlKey.SettingsSaveTimestamp) == file.SaveTimestamp, "The file and the rows are not of one save");
        foreach (var pair in all ? new[] { p.A, p.B } : [p.A])
            Check.Require(pair.Rules.Paused == paused && pair.Rules.ResumeAt == null && file.Pairs[pair.Id].Paused == paused && p.Runs(pair) != paused,
                $"{pair.Name}: known as paused {pair.Rules.Paused}, saved as {file.Pairs[pair.Id].Paused}, runs {p.Runs(pair)}");
        Check.Require(all || p.B.Rules.Paused && !p.Runs(p.B), "The other pair changed");
    }

    private static async Task TimedPauseTookEffect()
    {
        await using var p = await Paused.Open();
        var due = p.Tomorrow;
        await p.Say("resume", "--pair", p.A.Id);
        await HostWaits.Idle(p.Host, p.A.Id);
        await Harness.SqlTrace.LoseAnswer(() => p.PauseUntil(due), statement: SaveRow);
        await p.Agrees(p.A, due);
        Check.Require(p.WaitsUntil(due), "The pause does not wait for its time");
        await p.AResumes();
    }

    private static async Task TimedPauseResumed()
    {
        await using var p = await Paused.Open();
        var due = p.Tomorrow;
        await p.PauseUntil(due);
        await Harness.SqlTrace.LoseAnswer(() => p.Say("resume", "--pair", p.A.Id), statement: SaveRow);
        await p.Agrees(p.A, null);
        Check.Require(!p.StillWaitsUntil(due), "The wait of the ended pause went on");
    }

    private static async Task AnotherTimeTookEffect()
    {
        await using var p = await Paused.Open();
        var later = p.Tomorrow.AddDays(1);
        await p.PauseUntil(p.Tomorrow);
        await Harness.SqlTrace.LoseAnswer(() => p.PauseUntil(later), statement: SaveRow);
        await p.Agrees(p.A, later);
        Check.Require(p.WaitsUntil(later), "The pause does not wait for its new time alone");
        await p.AResumes();
    }

    // The end is saved once, and starts the pair once. The started pair saves for itself under its own log.
    private static async Task EndTookEffect()
    {
        await using var p = await Paused.Open();
        var due = p.Tomorrow;
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new Loop.RepairChecks.Log(lines.Enqueue);
        SyncShark.Host.DiagnosticLog.PairLog.Value = log;
        await p.PauseUntil(due);
        var before = p.Logs(p.A);
        var saves = 0;
        string[] Errors() => [.. lines.Where(line => line.Contains(nameof(Microsoft.Data.Sqlite.SqliteException), StringComparison.Ordinal))];
        await Harness.SqlTrace.LoseAnswer(async () =>
        {
            Check.Require(p.WaitsUntil(due), "The pause was not waiting for its time");
            await HostWaits.Until("the end was tried", () => Errors().Length != 0);
            await Check.Within("that try was over", ct => p.Host.Gate.WaitAsync(ct));
            p.Host.Gate.Release();
        }, statement: SaveRow, heard: sql =>
        {
            if (sql.StartsWith(SaveRow, StringComparison.Ordinal) && SyncShark.Host.DiagnosticLog.PairLog.Value == log) Interlocked.Increment(ref saves);
        });
        await p.Agrees(p.A, null);
        Check.Require(Errors() is [var line] && line.Contains("\tCommit\t", StringComparison.Ordinal), "The end was not saved in one try: " + string.Join(" | ", Errors()));
        Check.Require(saves == 1, $"The end was saved {saves} times");
        var run = p.Host.CurrentLog(p.A.Id)?.Id;
        Check.Require(run != null && p.Logs(p.A).Except(before).All(id => id == run), "The end started the pair more than once");
        Check.Require(p.B.Rules.Paused && !p.Runs(p.B), "The other pair changed");
    }

    private static async Task TimedPausesResumed()
    {
        await using var p = await Paused.Open();
        var due = p.Tomorrow;
        await p.Host.Pause(null, true, default, due);
        await Harness.SqlTrace.LoseAnswer(() => p.Say("resume"), statement: SaveRow);
        await p.Agrees(p.A, null);
        await p.Agrees(p.B, null);
        Check.Require(!p.StillWaitsUntil(due), "The wait of an ended pause went on");
    }

    // The refused commit leaves its transaction open, where its own connection still reads the new time.
    private static async Task TimedPauseUndone()
    {
        await using var p = await Paused.Open();
        var due = p.Tomorrow;
        await p.PauseUntil(due);
        Store.SettingsFileChecks.Raw(p.Host.Store!, "CREATE TABLE refused(id TEXT REFERENCES pair(id) DEFERRABLE INITIALLY DEFERRED);" +
            "CREATE TRIGGER refuse AFTER UPDATE OF state_json ON pair BEGIN INSERT INTO refused VALUES('absent'); END");
        await FailsWith(SQLitePCL.raw.SQLITE_CONSTRAINT, () => p.Host.Pause(p.A, true, default, due.AddDays(1)));
        await p.Agrees(p.A, due);
        Store.SettingsFileChecks.Raw(p.Host.Store!, "DROP TRIGGER refuse");
        Check.Require(p.WaitsUntil(due), "The refused change touched the wait");
        await p.AResumes();
    }

    // The save stands, but nothing can tell: the caller gets the error of the commit and not the one of the read after it.
    private static async Task TimedPauseUnread()
    {
        await using var p = await Paused.Open();
        var later = p.Tomorrow.AddDays(1);
        await p.PauseUntil(p.Tomorrow);
        await Harness.SqlTrace.LoseAnswer(() => FailsWith(SQLitePCL.raw.SQLITE_ERROR, () => p.Host.Pause(p.A, true, default, later)), unread: true, statement: SaveRow);
        Check.Require(p.A.Rules.ResumeAt == later, "The save did not stand");
    }

    private static async Task FailsWith(int code, Func<Task> save)
    {
        try { await save(); }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == code) { return; }
        throw new InvalidOperationException("The save was told as good");
    }
}
