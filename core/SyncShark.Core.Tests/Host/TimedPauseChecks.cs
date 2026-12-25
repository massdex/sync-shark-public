namespace SyncShark.Core.Tests.Host;

internal static class TimedPauseChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var a = await f.Add("A"); var b = await f.Add("B"); var due = DateTimeOffset.UtcNow.AddDays(1);
        await f.Host.Pause(null, true, default, due);
        Check.Require((await f.Host.List(default)).All(p => p.Rules is { Paused: true } && p.Rules.ResumeAt == due), "Pause All did not save both deadlines");
        await f.Host.Gate.WaitAsync();
        try {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(1);
            await f.Host.Pause(f.Host.Store!.Pairs.Find(b.Id)!, true, default, deadline);
            await f.Host.Pause(f.Host.Store.Pairs.Find(b.Id)!, true, default);
            await f.Host.Pause(f.Host.Store.Pairs.Find(a.Id)!, true, default, deadline);
        } finally { f.Host.Gate.Release(); }
        await WaitForResume();
        await f.Host.Pause(f.Host.Store!.Pairs.Find(a.Id)!, true, default, due);
        await f.Restart();
        Check.Require(f.Host.Progress(a.Id) == null && f.Host.Store!.Pairs.Find(b.Id)!.Rules is { Paused: true, ResumeAt: null }, "Restart lost a pause or retained the indefinite deadline");
        await f.Host.Gate.WaitAsync();
        try { await f.Host.Pause(f.Host.Store!.Pairs.Find(a.Id)!, true, default, DateTimeOffset.UtcNow); }
        finally { f.Host.Gate.Release(); }
        await WaitForResume();
        // Simulate a deadline that passed while the host was down.
        await f.Host.Store!.Pairs.SetPausedAsync([a.Id], true, default, DateTimeOffset.UtcNow);
        await f.Restart(); await WaitForResume();
        await f.Host.Pause(null, false, default);
        Check.Require(f.Host.Progress(b.Id) != null, "Resume All left an individually paused pair stopped");

        await f.Host.Pause(f.Host.Store!.Pairs.Find(a.Id), true, default, due);
        await f.Host.Pause(f.Host.Store.Pairs.Find(b.Id), true, default);
        var blocked = Directory.CreateDirectory(Path.Combine(f.Folder.FullName, ResourceNames.SettingsFile + ".new"));
        try { await f.Host.Pause(null, false, default); throw new InvalidOperationException("Resume All unexpectedly succeeded"); }
        catch (ItemFailedException e) when (e.Cause == TextKey.SettingsSaveFailed) { }
        Check.Require(f.Host.Store.Pairs.Find(a.Id)!.Rules.ResumeAt == due && f.Host.Store.Pairs.Find(b.Id)!.Rules is { Paused: true, ResumeAt: null }
            && f.Host.Progress(a.Id) == null && f.Host.Progress(b.Id) == null, "Failed Resume All changed a deadline or launched a runner");
        blocked.Delete(); await f.Restart();
        Check.Require((await f.Host.List(default)).All(p => p.Rules.Paused), "Shutdown or startup retried Resume All");
        await f.Host.Pause(null, false, default);
        Check.Require(f.Host.Progress(a.Id) != null && f.Host.Progress(b.Id) != null, "Explicit Resume All did not launch both pairs");

        async Task WaitForResume() {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true) {
                var generation = f.Host.Generation;
                if (f.Host.Progress(a.Id) != null) break;
                await f.Host.Watch(new(generation), stop.Token);
            }
            Check.Require(f.Host.Store!.Pairs.Find(a.Id)!.Rules is { Paused: false, ResumeAt: null } && f.Host.Progress(b.Id) == null,
                "Expiry did not clear only the due pause");
        }
    }
}
