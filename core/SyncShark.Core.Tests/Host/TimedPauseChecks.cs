using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class TimedPauseChecks
{
    public static Task Run() => Check.All(
        new(nameof(Deadline), Deadline),
        new(nameof(DeadlineAcrossRestart), DeadlineAcrossRestart),
        new(nameof(DeadlineNotSaved), DeadlineNotSaved),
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

    // When the end of the pause cannot be saved the pair stays paused with its time, and one line says why. The next start of the app resumes it.
    private static async Task DeadlineNotSaved()
    {
        await using var p = await Paused.Open(); var due = p.Tomorrow;
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        SyncShark.Host.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Enqueue);
        await p.Host.Pause(p.A, true, default, due); lines.Clear();
        Store.SettingsFileChecks.Raw(p.Host.Store!, "CREATE TRIGGER full BEFORE UPDATE ON pair BEGIN SELECT RAISE(ABORT,'full'); END");
        Check.Require(p.Clock.AdvanceToNextTimer() && p.Clock.GetUtcNow() == due, "The pause was not waiting for its deadline");
        await HostWaits.Until("the failed save was logged", () => !lines.IsEmpty);
        Store.SettingsFileChecks.Raw(p.Host.Store!, "DROP TRIGGER full"); // From here on another try would succeed.
        Check.Require(!p.Clock.AdvanceToNextTimer() && lines.Count == 1, "The end of the pause was tried again, or logged more than once: " + string.Join(" | ", lines));
        Check.Require(!p.Runs(p.A) && p.A.Rules is { Paused: true } && p.A.Rules.ResumeAt == due, "A failed save ended the pause or lost its time");
        await p.Restart();
        await p.AResumes();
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
