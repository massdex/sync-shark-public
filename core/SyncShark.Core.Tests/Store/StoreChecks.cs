using System.Security.Cryptography;

namespace SyncShark.Core.Tests.Store;

/// <summary>Runs the store's scenarios in order on one shared store and holds what they share.</summary>
internal static class StoreChecks
{
    public static async Task Run()
    {
        using var schema = typeof(Db).Assembly.GetManifestResourceStream(Db.SchemaResource)!;
        Check.Require(Convert.ToHexString(SHA256.HashData(schema)).Equals(SchemaPin.Sha256, StringComparison.OrdinalIgnoreCase), "Embedded schema differs");
        var temp = Directory.CreateTempSubdirectory();
        var path = Path.Combine(temp.FullName, "store.db");
        try
        {
            await using (var db = await Db.OpenAsync(path, default))
            {
                using (var c = db.Connect()) Check.Require((long)c.Scalar(SqlKey.Version)! == Db.CurrentVersion, "A new store is not of the current version");
                var pair = new PairDef("pair", "Pair", temp.FullName, "", "dropbox", "account", new([new("excluded")], []), null, null);
                await db.Pairs.AddAsync(pair, default);
                await PauseAll(db, pair);
                await RecordingChecks.RetryAmongFresh(db, pair);
                await RecordingChecks.RefusedOlderVersion(db, pair);
                await RecordingChecks.ScannedTimes(db, pair);
                await SyncShark.Cases.Tests.Store.ScanEndCases.Run(db, temp.FullName);
                await ObservationChecks.Observations(db, pair);
                await ObservationChecks.RoundWithSettingsWrite(temp.FullName);
                await ObservationChecks.ChoiceStaysWithFolder(temp.FullName);
                await ObservationChecks.LookAtMovedLeftOutFile(temp.FullName);
                await ObservationChecks.RemotePageWithReservedName(db, pair.Id);
                await RepairSessionChecks.Repair(db, pair.Id);
                await RepairSessionChecks.RangeEvidence(db, pair);
                await ObservationChecks.PreparedIgnores(db, pair);
                await RecordingChecks.Recording(db, pair.Id);
                await RecordingChecks.EarlyEcho(db, pair.Id);
                await StoreLookupChecks.PreviewSnapshot(db, pair.Id);
                StoreLookupChecks.LookupPlans(db, pair.Id);
                await StoreMoveChecks.MoveRules(db, pair.Id);
                await ObservationChecks.FolderReplacement(db, pair.Id);
                await TombstoneChecks.Run(db, pair);
                await ObservationChecks.FolderBecameFile(db, pair.Id);
                await ObservationChecks.ClashOfKinds(db, pair.Id);
                await StoreLookupChecks.PathsById(db, pair.Id, path);
            }
            await MissedMigration(path);
            await CloudStoreChecks.CloudStore(temp.FullName);
            await StoreMoveChecks.FolderMoveStatements(temp.FullName);
            await StoreMoveChecks.ConfirmedMoveNotesDropbox(temp.FullName);
            await StoreMoveChecks.MoveOnPcNotesNoDropbox(temp.FullName);
            await StoreMoveChecks.AnswerForAnotherFolder(temp.FullName);
            await FullDiskChecks.FullDisk(temp.FullName);
            Check.Require(!File.Exists(path + "-wal") && !File.Exists(path + "-shm"), "Store disposal left WAL sidecars open");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    // The previous store already has notices and agreements, but no record of which files a scan missed.
    private static async Task MissedMigration(string path)
    {
        const string pair = "pair", file = "previous";
        await using (var old = await Db.OpenAsync(path, default))
        {
            await Local(old, pair, file, new(false, 1, 2, 3));
            await Remote(old, pair, file, new(false, "file", "rev", "hash", 2, 1));
            var row = (await Row(old, pair, file))!;
            await old.Base.RecordAsync(pair, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
            SettingsFileChecks.Raw(old, "ALTER TABLE item DROP COLUMN base_missed; PRAGMA user_version=7");
        }
        await using var upgraded = await Db.OpenAsync(path, default);
        using var c = upgraded.Connect();
        Check.Require((long)c.Scalar(SqlKey.Version)! == Db.CurrentVersion &&
            (await Row(upgraded, pair, file))?.Base is { Missed: false, RemoteHash: "hash", LocalSize: 2 }, "Upgrade changed an existing agreement");
    }

    // Pausing several pairs is one write: all of them or none.
    private static async Task PauseAll(Db db, PairDef pair)
    {
        var other = pair with { Id = "second" };
        await db.Pairs.AddAsync(other, default);
        using (var c = db.Connect()) {
            using var cmd = c.Connection.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER reject_pause BEFORE UPDATE OF state_json ON pair WHEN OLD.id='second' BEGIN SELECT RAISE(ABORT,'save failed'); END";
            cmd.ExecuteNonQuery();
            try { await db.Pairs.SetPausedAsync([pair.Id,other.Id],true,default); throw new InvalidOperationException("Expected save failure"); }
            catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { }
            Check.Require((await db.Pairs.ListAsync(default)).All(p => !p.Rules.Paused),"Pause all left a partial update");
            cmd.CommandText = "DROP TRIGGER reject_pause"; cmd.ExecuteNonQuery();
        }
        await db.Pairs.SetPausedAsync([pair.Id,other.Id],true,default);
        Check.Require((await db.Pairs.ListAsync(default)).All(p => p.Rules.Paused),"Pause all missed a pair");
        await db.Pairs.SetPausedAsync([pair.Id,other.Id],false,default);
        Check.Require((await db.Pairs.ListAsync(default)).All(p => !p.Rules.Paused),"Resume all missed a pair");
        await db.Pairs.RemoveAsync(other.Id,default);
    }

    internal static Task<ItemRow?> Row(Db db, string p, string name) => Task.FromResult(db.Pairs.Find(p,PathNames.Key(name)));

    internal static Task Local(Db db, string p, string name, LocalFacts? f) => db.Observed.ApplyLocalAsync(p, [new(name, f)], null, default);
    internal static Task Remote(Db db, string p, string name, RemoteFacts? f) => db.Observed.ApplyRemoteAsync(p, [new(name, f)], null, default);
    internal static async Task<Notice?> NoticeFor(Db db, string p, string path)
    {
        await foreach (var notice in db.Notices.NoticesAsync(p, default))
            if (notice.Path == path) return notice;
        return null;
    }
}
