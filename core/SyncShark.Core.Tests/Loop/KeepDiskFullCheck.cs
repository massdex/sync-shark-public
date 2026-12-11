using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Loop;

internal static class KeepDiskFullCheck
{
    public static async Task Run()
    {
        using var pc = new PcUser(); var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System);
        var pair = (await RepairChecks.Bound(root, cloud)) with { Id = Guid.NewGuid().ToString("N") };
        byte[] bytes = [1, 2]; var remote = cloud.User.Create(pair.RemoteRoot + "/item", bytes);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default); await db.Pairs.AddAsync(pair, default);
        var log = new RepairChecks.Log(); await using var volume = new VolumeFeed(root, db.Observed, log);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var ct = stop.Token;
        int pauses = 0; PairPhase? previous = null; var phaseGate = new object(); PairLoop loop = null!;
        loop = new(pair, db, volume, new LocalWrites(), () => (cloud, cloud), SettingsParser.Load(), log, TimeProvider.System,
            () => (true, true), (_, _) => Task.CompletedTask, () => {
                lock (phaseGate)
                {
                    var phase = loop.Status.Phase;
                    if (phase == PairPhase.DiskFull && previous != phase) Interlocked.Increment(ref pauses);
                    previous = phase;
                }
            });
        CloudFiles.Register(pair);
        try
        {
            long key = CloudFiles.CfConnectSyncRoot(root, (req, path, version, at, length) =>
                loop.FetchAsync(req, Path.GetRelativePath(root, path), version, at, length, ct).GetAwaiter().GetResult(), _ => {}, log);
            try
            {
                CloudFiles.CfCreatePlaceholders(root, "item", (remote.Rev!, remote.Hash!, remote.Size), DateTimeOffset.FromUnixTimeSeconds(remote.Modified));
                cloud.DuringDownload = () => throw new System.ComponentModel.Win32Exception(112);
                loop.Pin("item", true); var path = Path.Combine(root, "item");
                await db.Observed.ApplyLocalAsync(pair.Id, [new("item", LocalStat.Read(path))], volume.Head(), ct);
                await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, ct);
                var pump = volume.RunAsync(ct); var run = Task.Run(() => loop.RunAsync(ct), ct);
                try
                {
                    while (loop.Status.Phase != PairPhase.DiskFull) { ct.ThrowIfCancellationRequested(); if (run.IsCompleted) await run; await Task.Yield(); }
                    Check.Require(db.Pairs.VisibleNotice(pair.Id, "item") == null, "Keep created a per-file error");
                    cloud.DuringDownload = null;
                    while (loop.Status.Phase != PairPhase.Idle) { ct.ThrowIfCancellationRequested(); if (run.IsCompleted) await run; await Task.Yield(); }
                    Check.Require(pauses == 1 && db.Pairs.Find(pair.Id, PathNames.Key("item"))?.Local is {} local && !LocalFacts.IsOnlineOnlyAttributes(local.Cloud)
                        && File.ReadAllBytes(path).SequenceEqual(bytes), "Keep did not recover from one pair pause");
                }
                finally { stop.Cancel(); try { await Task.WhenAll(pump, run); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { } }
            }
            finally { CloudFiles.CfDisconnectSyncRoot(key); }
        }
        finally { CloudFiles.Unregister(pair.Id); }
    }
}
