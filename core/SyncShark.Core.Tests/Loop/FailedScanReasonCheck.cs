using System.Security.AccessControl;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>When the scan of a pair or of a folder fails as a whole, the wait that Home shows says in a sentence which folder could not be read, and where.</summary>
internal static class FailedScanReasonCheck
{
    private const string Again = "again";

    public static Task Run() => Check.All([
        new("PairOnPc", () => Failed("", Side.Local, TextKey.ReadLocalFailed, p => p.LocalRoot)),
        new("PairInDropbox", () => Failed("", Side.Remote, TextKey.ReadDropboxFailed, p => p.RemoteRoot)),
        new("FolderInDropbox", () => Failed(Again, Side.Remote, TextKey.ReadDropboxFailed, _ => Again))]);

    private static async Task Failed(string range, Side side, TextKey sentence, Func<PairDef, string> folder)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock);
        Directory.CreateDirectory(pc.At("pair/" + Again)); cloud.User.CreateFolder(pair.RemoteRoot + "/" + Again);
        pair = pair with { Rules = pair.Rules with { FirstSynced = true, FirstSyncs = [new(range, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] } };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock); await db.Pairs.AddAsync(pair, default);
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        var reader = new PairLoopChecks.Reader(cloud) { Listing = side == Side.Remote ? (_, _, _) => throw new IOException("refused") : null };
        var rights = side == Side.Local ? AclFixture.Deny(pair.LocalRoot, (uint)FileSystemRights.ListDirectory) : null;
        try
        {
            await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
            var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
            using var stop = new CancellationTokenSource();
            var running = Task.Run(() => loop.RunAsync(stop.Token)); var pump = volume.RunAsync(stop.Token);
            string? reason = null;
            try { await PairLoopChecks.Comes(loop, clock, stop, running, "the failed scan waits for its next try", () => (reason = loop.Activity?.WaitReason) != null); }
            finally { await RepairChecks.Stopped(Task.WhenAll(running, pump), stop); }
            Check.Require(reason == Text.Get(sentence, (TextArg.Path, folder(pair)), (TextArg.Message, "")).TrimEnd(), $"The failed scan is shown as \"{reason}\"");
        }
        finally { if (rights != null) AclFixture.Restore(pair.LocalRoot, rights); }
    }
}
