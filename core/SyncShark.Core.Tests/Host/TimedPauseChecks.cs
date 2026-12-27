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
        new(nameof(FailedResumeAll), FailedResumeAll));

    // Two pairs on a host whose clock moves only when the check moves it.
    private sealed class Paused(HostContractChecks.Fixture f, FakeTimeProvider clock, string a, string b) : IAsyncDisposable
    {
        internal FakeTimeProvider Clock => clock;
        internal SyncShark.Host.Host Host => f.Host;
        internal DateTimeOffset Tomorrow => Clock.GetUtcNow().AddDays(1);
        internal PairDef A => Host.Store!.Pairs.Find(a)!;
        internal PairDef B => Host.Store!.Pairs.Find(b)!;
        internal string SettingsStage => Path.Combine(f.Folder.FullName, ResourceNames.SettingsFile + ".new");
        internal bool Runs(PairDef pair) => Host.Progress(pair.Id) != null;

        internal static async Task<Paused> Open()
        {
            var clock = new FakeTimeProvider();
            var f = new HostContractChecks.Fixture(clock: clock); await f.Start();
            return new(f, clock, (await f.AddPaused("A")).Id, (await f.AddPaused("B")).Id);
        }

        internal Task Restart() => f.Restart();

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
        SyncShark.Host.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Enqueue);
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
        SyncShark.Host.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Enqueue);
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
}
