using System.Globalization;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Cases.Tests.Activity;

namespace SyncShark.Android.Tests;

/// <summary>Runs the shared index cases in app-private storage and follows the index through a host's start, restart and pruning.</summary>
internal static class ActivityIndexTests
{
    // proc(5): rchar counts the bytes this process asked read calls for, cached or not.
    internal static long BytesRead() => long.Parse(File.ReadLines("/proc/self/io").Single(line => line.StartsWith("rchar:", StringComparison.Ordinal))["rchar:".Length..], CultureInfo.InvariantCulture);

    internal static async Task Run(Context context, Func<string, ILocalFiles, Task> test)
    {
        using var disk = new TestStorage(context);
        await test(disk.State, disk.Files);
    }

    internal static async Task HostLifetime(TestHost host)
    {
        const string id = "pair";
        await host.Open();
        await host.Add(id);
        await host.Store.Pairs.SetPausedAsync([id], true, default);
        var log = ResourceNames.NewId();
        var names = ScreensTests.SeedActivity(host, id, logId: log);
        var path = new LogFiles().Resolve(host.Disk.State, id, log)!;
        var copy = path + ResourceNames.ActivitySuffix;
        var expired = new LogFiles().Resolve(host.Disk.State, id, ResourceNames.NewId())!;
        var orphan = new LogFiles().Resolve(host.Disk.State, id, ResourceNames.NewId())! + ResourceNames.ActivitySuffix;
        foreach (var old in new[] { expired, expired + ResourceNames.ActivitySuffix, orphan }) File.WriteAllText(old, "");
        File.SetLastWriteTimeUtc(expired, DateTime.UnixEpoch);

        async Task<DateTime> Started()
        {
            await host.Start();
            await StageLimit.Run("activity index at host start", async token => {
                while (!ActivityIndexCases.Available(host.ServiceEndpoint.Host, path)) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
            });
            var query = new ActivityQuery(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1), ActivityFilter.FileChanges, "sample-", [], []);
            var page = ApiExchange.Required<ActivityPage>(await host.ServiceEndpoint.Api.Call("activity.page", new ActivityRequest(ActivityRead.Open, query, Pair: id)));
            Check.Require(page.Rows.Select(row => row.Line.Event.Path).SequenceEqual(names[..^1]) && page.OlderAvailable, "The first page is not the seeded rows");
            return File.GetLastWriteTimeUtc(copy);
        }
        var first = await Started();
        Check.Require(!File.Exists(expired) && !File.Exists(expired + ResourceNames.ActivitySuffix) && !File.Exists(orphan), "Prune kept an expired log or a copy without its log");
        await host.Stop();
        Check.Require(File.Exists(copy), "Stopping removed the index");
        await host.Open();
        Check.Require(await Started() == first, "A restart wrote the index again");
        await host.Stop();
        File.Delete(path);
        await host.Open();
        await host.Start();
        Check.Require(!File.Exists(copy), "The next start kept the copy of a deleted log");
    }
}
