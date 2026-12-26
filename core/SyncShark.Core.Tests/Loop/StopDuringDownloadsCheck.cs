using System.Collections.Concurrent;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

/// <summary>The pair is stopped while one of two downloads still runs: the finished one is recorded with its conflict notice, the other one starts again.</summary>
internal static class StopDuringDownloadsCheck
{
    private const string Finished = "finished", Running = "running";

    public static async Task Run()
    {
        byte[] mine = [2, 2], theirs = [3, 3, 3], large = [4, 4, 4, 4];
        await using var f = await SyncedPair.Synced(Finished, Running);
        File.WriteAllBytes(f.At(Finished), mine); File.SetLastWriteTimeUtc(f.At(Finished), DateTime.UtcNow.AddHours(-1));
        await f.Observe(f.Seen(Finished));
        var won = f.cloud.User.Edit("/Parent/" + Finished, theirs); var waiting = f.cloud.User.Edit("/Parent/" + Running, large);
        await f.ObserveDropbox();

        var first = new Downloads(f.cloud, holds: true);
        await Session(f, first, f.pc.Files, new(), (_, running, _) => Host.HostWaits.Comes("one finished download and one that runs", Task.WhenAll(first.Placed.Task, first.Held.Task), running));
        await f.Reopen();
        Check.Require(f.Row(Finished)?.Base?.RemoteRev == won.Rev, $"The finished download was not recorded at the stop: {f.Row(Finished)}");
        Check.Require(f.Row(Running) is { LastError: null, Base: { } old } && old.RemoteRev != waiting.Rev && File.ReadAllBytes(f.At(Running)) is [1], $"The download that was stopped was recorded: {f.Row(Running)}");

        var second = new Downloads(f.cloud, holds: false);
        await Session(f, second, f.pc.Files, new(), (loop, running, stop) => RepairChecks.Until("the pair settled after the next start", Task.CompletedTask, running, stop,
            () => f.Row(Running)?.Base?.RemoteRev == waiting.Rev && RepairChecks.Quiet(loop, f.db, f.pair, stop)));
        Check.Require(second.Asked.SequenceEqual(["/Parent/" + Running]), "Downloaded after the next start: " + string.Join(", ", second.Asked));
        Check.Require(File.ReadAllBytes(f.At(Finished)).SequenceEqual(theirs) && File.ReadAllBytes(f.At(Running)).SequenceEqual(large), "A file does not hold Dropbox's version");
        var notice = f.db.Pairs.VisibleNotice(f.pair.Id, Finished)?.LastError;
        Check.Require(SavedNotice.Read(notice).Reason == nameof(TextKey.InfoNewestRemoteWon) && SavedNotice.KeptEntry(notice) is { } entry &&
            File.ReadAllBytes(Path.Combine(f.pc.OwnBin, entry, Finished)).SequenceEqual(mine), "The conflict notice, or the version it names in the bin, is gone: " + notice);
    }

    // One start of the pair's own loop, from what is stored to its stop.
    internal static async Task Session(SyncedPair f, IRemoteReader reader, ILocalFiles files, CancellationTokenSource stop, Func<PairLoop, Task, CancellationToken, Task> until)
    {
        using var ends = stop;
        var log = new RepairChecks.Log(line => { if (line.Split(LogLine.FieldSeparator) is ["Effect", nameof(Op.Download), Finished, ..]) (reader as Downloads)?.Placed.TrySetResult(); });
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(f.pair.LocalRoot, f.db.Observed, log), f.db.Observed, _ => { }) { Walks = 1, WalksEveryStart = false };
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], volume.Head(), default);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        var loop = new PairLoop(f.pair, f.db, volume, files, _ => new((reader, f.cloud)), SettingsParser.Load(), log, TimeProvider.System);
        var running = loop.RunAsync(stop.Token);
        try { await until(loop, running, stop.Token); }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    private sealed class Downloads(FakeDropbox account, bool holds) : PairLoopChecks.Reader(account)
    {
        internal readonly TaskCompletionSource Placed = new(TaskCreationOptions.RunContinuationsAsynchronously), Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ConcurrentQueue<string> Asked = new();
        public override async Task<Stream> DownloadAsync(string path, string rev, CancellationToken ct)
        {
            Asked.Enqueue(path);
            if (holds && path == "/Parent/" + Running) { Held.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
            return await base.DownloadAsync(path, rev, ct);
        }
    }
}
