using SQLitePCL;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Store;

/// <summary>The store names a full disk.</summary>
internal static class FullDiskChecks
{
    [System.Runtime.InteropServices.DllImport("e_sqlite3")] private static extern int sqlite3_exec(nint db, byte[] sql, nint row, nint context, nint error);
    // Every database file opened while this is installed keeps its present size, as on a full disk.
    private static readonly OpenHook NoGrowth = (db, _, _) => sqlite3_exec(db, "PRAGMA max_page_count=1\0"u8.ToArray(), 0, 0, 0);

    /// <summary>A trigger whose text index is written only by the commit, so a full disk fails the commit and not a statement.</summary>
    internal static string FillAtCommit(string change) => "CREATE VIRTUAL TABLE filler USING fts5(data,content='',columnsize=0);" +
        $"CREATE TRIGGER fill AFTER {change} BEGIN INSERT INTO filler(rowid,data) VALUES(1,hex(zeroblob(10000))); END";

    /// <summary>Requires the action to report a full disk as one when no database file can grow.</summary>
    internal static async Task DiskFull(Func<Task> action)
    {
        try { await WithoutGrowth(action); }
        catch (InsufficientSpaceException e) when (e.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: raw.SQLITE_FULL }) { return; }
        throw new InvalidOperationException("The store grew on a full disk");
    }

    internal static async Task WithoutGrowth(Func<Task> action)
    {
        Check.Require(sqlite3_auto_extension(NoGrowth) == 0, "Could not limit the store");
        try { await action(); }
        finally { sqlite3_cancel_auto_extension(NoGrowth); }
    }

    // Opening, committing and backing up each name a full disk; another backup failure keeps SQLite's reason.
    internal static async Task FullDisk(string root)
    {
        var path = Path.Combine(root, "full.db");
        await DiskFull(() => Db.OpenAsync(path, default));
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(new("p", "Pair", root, "", "dropbox", "account", new([], []), null, null), default);
            SettingsFileChecks.Raw(db, FillAtCommit("UPDATE OF last_error ON pair"));
            await DiskFull(() => db.Pairs.SetPairErrorAsync("p", nameof(TextKey.FailRootChanged), default));
            Check.Require(db.Pairs.Find("p")!.LastError == null, "A failed commit was kept");
        }
        await DiskFull(() => { StoreBackup.CopyTo(path, Path.Combine(root, "copy.db")); return Task.CompletedTask; });
        var damaged = Path.Combine(root, "damaged.db");
        await File.WriteAllTextAsync(damaged, new string('x', 4096));
        try { StoreBackup.CopyTo(damaged, Path.Combine(root, "other.db")); throw new InvalidOperationException("A damaged store was copied"); }
        catch (IOException e) { Check.Require(e.InnerException is Microsoft.Data.Sqlite.SqliteException cause && e.Message == cause.Message, "The backup failure lost its reason"); }
    }
}
