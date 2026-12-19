using SyncShark.Core.Act;
using SyncShark.Core.Contracts;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Loop;

internal static class RootTickChecks
{
    // A requested Repair covers the whole pair and marks the owned root in sync.
    public static async Task Run()
    {
        using var pc = new Convergence.PcUser();
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        if (!PlaceholdersChecks.RegistrationAvailable(root, nameof(RootTickChecks))) return;
        var account = new FakeDropbox(TimeProvider.System);
        var pair = (await RepairChecks.Bound(root, account)) with { Id = Guid.NewGuid().ToString("N") };
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "leaf.txt"), "fixture");
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var requests = new List<string[]>();
        var log = new RepairChecks.Log(line => {
            if (line.Split(LogLine.FieldSeparator) is ["Stage", nameof(PairLoop.RequestRepair), ..] fields) requests.Add(fields);
        });
        // Both feed cursors exist and no whole-pair first sync is pending, so a session start runs only the requested Repair.
        await db.Observed.ApplyLocalAsync(pair.Id, [], new JournalPosition(1, 0), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], "cursor", default);
        CloudFiles.Register(pair);
        try
        {
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, _, _, at, length) => CloudFiles.CfExecute(request, at, length, null), _ => { }, log);
            try
            {
                using var handle = LocalNative.Open(root, LocalNative.MarkAccess | LocalNative.ReadAttributes, FileShare.ReadWrite);
                CloudFiles.CfSetInSyncState(handle, false);
                bool repairing = false, finished = false;
                using var stop = new CancellationTokenSource();
                await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
                PairLoop? loop = null;
                loop = new(pair, db, volume, Convergence.PcUser.Device(), _ => (account, account), SettingsParser.Load(), log, TimeProvider.System,
                    () => (true, CloudFiles.Binding(root, pair.Id)), (_, _) => Task.CompletedTask, () => {
                        if (loop!.Status.Phase == PairPhase.Repairing) repairing = true;
                        else if (repairing && loop!.Status.Phase == PairPhase.Observing) { finished = true; stop.Cancel(); }
                    });
                loop.RequestRepair(requested: false, reason: nameof(VolumeFeed));
                loop.RequestRepair();
                try { await loop.RunAsync(stop.Token); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                Check.Require(requests is [[_, _, "", var cause, LogLine.Requested]] &&
                    cause == Text.Get(TextKey.RepairCauseDetail, (TextArg.Reason, nameof(VolumeFeed)), (TextArg.Value, "")),
                    "Pending Repairs did not keep the original cause and user request in one whole-pair scan");
                Check.Require(repairing && finished, "The requested Repair did not run");
                Check.Require(DueBatch.Read(db, pair.Id, long.MaxValue, int.MaxValue, default).Batch.Rows.Any(row => row.Key == PathNames.Key("sub/leaf.txt")), "The whole-pair Repair did not nominate its file");
                CloudFiles.CfGetPlaceholderInfo(handle, out var synced);
                Check.Require(synced, "A whole-pair Repair did not mark the root in sync");
            }
            finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        }
        finally { CloudFiles.Unregister(pair.Id); }
    }
}
