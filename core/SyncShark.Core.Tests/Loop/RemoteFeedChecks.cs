using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Loop;

internal static class RemoteFeedChecks
{
    public static async Task Run()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var account = new FakeDropbox(TimeProvider.System);
            var pair = await RepairChecks.Bound(dir.FullName, account);
            await using var db = await Db.OpenAsync(Path.Combine(dir.FullName, "fixture.db"), default);
            await db.Pairs.AddAsync(pair, default);
            var scope = new PathScope(pair, DriveType.Fixed); var feed = new RemoteFeed.RemoteFeed(pair, () => scope, account, db.Observed);
            var cursor = account.Snapshot(pair.RemoteRoot).Cursor;
            account.User.CreateFolder("/Parent/first"); account.User.CreateFolder("/Parent/second");
            using var stop = new CancellationTokenSource();
            var run = feed.RunAsync(cursor, () => {}, stop.Token);
            try
            {
                while (!feed.CaughtUp) { if (run.IsCompleted) await run; await Task.Yield(); }
                Check.Require(await db.Observed.RemoteCursorAsync(pair.Id, default) == account.Snapshot(pair.RemoteRoot).Cursor, "Terminal page cursor missing");
                var due = await db.Observed.TakeDueAsync(pair.Id, 0, int.MaxValue, default);
                Check.Require(due.Rows.Select(r => r.Path).Order().SequenceEqual(new[]{"first", "second"}), "Paged feed lost a relative path");
            }
            finally { stop.Cancel(); try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) {} }
        }
        finally { dir.Delete(true); }
    }
}
