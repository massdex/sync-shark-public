using SQLitePCL;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Host;

/// <summary>A failed store read delays only the start or release that needs it.</summary>
internal static class StorageStartChecks
{
    internal static Task Run()
    {
        var cases = new List<Check>();
        foreach (var code in new[] { raw.SQLITE_FULL, raw.SQLITE_CANTOPEN, raw.SQLITE_IOERR_TRUNCATE, raw.SQLITE_IOERR_SHMOPEN, raw.SQLITE_IOERR_SHMSIZE })
            foreach (var step in new[] { "open", "list", "release" })
                cases.Add(new($"{step} {code}", () => Wait(step, code)));
        cases.Add(new(nameof(DelayedRefusal), DelayedRefusal));
        cases.Add(new("stop", () => Wait("open", raw.SQLITE_FULL, cancel: true)));
        cases.Add(new("restriction", () => Wait("release", raw.SQLITE_FULL, cancel: true)));
        foreach (var reason in new[] { "version", "damaged", "settings", "read", "absent" })
            cases.Add(new(reason, () => Refusal(reason)));
        return Check.All([.. cases]);
    }

    private static async Task<PairDef[]> Seed(HostContractChecks.Fixture f)
    {
        var path = ResourceNames.DatabasePath(f.Folder.FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var db = await Db.OpenAsync(path, default);
        foreach (var name in new[] { "A", "B" }) {
            f.Cloud.User.CreateFolder("/" + name);
            var pair = new PairDef(ResourceNames.NewId(), name, f.Folder.CreateSubdirectory(name).FullName, "/" + name,
                f.Cloud.Provider, "account", new([], [], FirstSynced: true), null, null);
            await db.Pairs.AddAsync(await f.Bound(pair), default);
        }
        return [.. await db.Pairs.ListAsync(default)];
    }

    private static async Task Wait(string step, int code, bool cancel = false)
    {
        var clock = new FakeTimeProvider();
        await using var f = new HostContractChecks.Fixture(clock: clock);
        using var stop = new CancellationTokenSource();
        var pairs = await Seed(f);
        var host = f.Host;
        var api = new HostApi(host, f.Commands);
        async Task<HostInfo> Status() => (HostInfo)(await api.Call(ApiWire.CallFrame("host.get", new Empty(), null), default)).Value!;
        if (step != "open") await host.AttachAsync(f.Folder.FullName, stop.Cancel, default);
        var release = step == "release";
        if (release) {
            await host.SetRunnersHeldAsync(true, default, "offline");
            await host.StartAsync(default);
        }
        var attempts = 0;
        OpenHook fault = (_, _, _) => { Interlocked.Increment(ref attempts); return code; };
        Check.Require(sqlite3_auto_extension(fault) == 0, "Could not block the store");
        Task work;
        try {
            if (step == "open") await host.AttachAsync(f.Folder.FullName, stop.Cancel, default);
            work = release ? host.SetRunnersHeldAsync(false, stop.Token) : host.StartAsync(stop.Token);
            if (work.IsCompleted) await work;
            var status = await Status();
            Check.Require(!work.IsCompleted && attempts > 0 && pairs.All(p => host.Progress(p.Id) == null) &&
                (release ? host.HoldReason == "offline" : status is { State: HostInfo.Starting, Reason: not null }),
                $"No wait: {status.State} {status.Reason}");
            Check.Require(status.Reason == "Storage unavailable. Check the free space. Sync Shark will retry automatically.", "Wrong storage reason");
            if (!release) Check.Require((await f.Call(0, "status")).TrimEnd() == status.Reason, "Status lost the wait");
            var before = attempts;
            Check.Require(clock.AdvanceToNextTimer(), "Missing first wait");
            await HostWaits.Until("another read", () => Volatile.Read(ref attempts) > before || work.IsCompleted);
            await Check.Within("the read released the gate", ct => host.Gate.WaitAsync(ct));
            host.Gate.Release();
            Check.Require(!work.IsCompleted && attempts == before + 1, "Did not retry exactly one read");
        } finally { sqlite3_cancel_auto_extension(fault); }
        if (cancel) {
            if (release) stop.Cancel();
            else await f.Call(0, "host", "stop");
            try { await HostWaits.Comes("cancelled read", work); throw new InvalidDataException("Cancellation ignored"); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Check.Require((await Status()).Reason == null && pairs.All(p => host.Progress(p.Id) == null), "Stale wait or runner after cancellation");
            if (!release) return;
            Check.Require(host.HoldReason == "offline", "Restriction lost the hold");
            await host.SetRunnersHeldAsync(false, default);
        } else {
            if (release) await f.Call(0, "pause", "--pair", pairs[1].Id);
            await HostWaits.Until("second wait", clock.AdvanceToNextTimer);
            await HostWaits.Comes("storage recovered", work);
        }
        Check.Require(await Status() is { State: HostInfo.Ready, Reason: null } && host.HoldReason == null, "Recovery left a wait");
        foreach (var pair in pairs) {
            // A pause without a runner has its own stage log, not a launch.
            var run = !release || cancel || pair != pairs[1];
            Check.Require((host.Progress(pair.Id) != null) == run && (!run || Directory.GetFiles(host.Logs,
                pair.Id + ResourceNames.LogNameSeparator + ResourceNames.LogPattern).Length == 1), "Wrong launch count for " + pair.Name);
        }
    }

    private static async Task DelayedRefusal()
    {
        var clock = new FakeTimeProvider();
        await using var f = new HostContractChecks.Fixture(clock: clock);
        await Seed(f);
        OpenHook fault = (_, _, _) => raw.SQLITE_CANTOPEN;
        Check.Require(sqlite3_auto_extension(fault) == 0, "Could not block the store");
        Task start;
        try {
            await f.Host.AttachAsync(f.Folder.FullName, () => { }, default);
            start = f.Host.StartAsync(default);
        } finally { sqlite3_cancel_auto_extension(fault); }
        var generation = f.Host.Changes.Generation;
        File.Delete(SettingsFile.PathFor(ResourceNames.DatabasePath(f.Folder.FullName)));
        Check.Require(clock.AdvanceToNextTimer(), "No wait before refusal");
        await HostWaits.Comes("missing settings refused", start);
        Check.Require(f.Host.StartupState == ApiResult.Refused && f.Host.StorageReason == null &&
            f.Host.Changes.Generation > generation && f.Host.Store == null, "Delayed refusal did not replace the wait");
    }

    private static async Task Refusal(string reason)
    {
        await using var f = new HostContractChecks.Fixture(clock: new FakeTimeProvider());
        var path = ResourceNames.DatabasePath(f.Folder.FullName);
        if (reason != "absent") await Seed(f);
        if (reason == "version") {
            await using var db = await Db.OpenAsync(path, default);
            Store.SettingsFileChecks.Raw(db, $"PRAGMA user_version={Db.CurrentVersion + 1}");
        }
        if (reason == "damaged") await File.WriteAllTextAsync(path, "not a database");
        if (reason == "settings") File.Delete(SettingsFile.PathFor(path));
        OpenHook fault = (_, _, _) => raw.SQLITE_IOERR_READ;
        if (reason == "read") Check.Require(sqlite3_auto_extension(fault) == 0, "Could not fail a read");
        try { await f.Host.AttachAsync(f.Folder.FullName, () => { }, default); }
        finally { if (reason == "read") sqlite3_cancel_auto_extension(fault); }
        Check.Require(f.Host.Store == null && (f.Host.Refusal == null) == (reason == "absent"), "Unexpected open outcome: " + reason);
        await HostWaits.Comes("unblocked start", f.Host.StartAsync(default));
        Check.Require(f.Host.StartupState == (reason == "absent" ? HostInfo.Ready : ApiResult.Refused), "Wrong startup state");
    }
}
