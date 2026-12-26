using Microsoft.Data.Sqlite;

namespace SyncShark.Core.Store;

/// <summary>Copies a consistent snapshot without opening the source for writing.</summary>
public static class StoreBackup
{
    /// <summary>Writes a consistent snapshot of the database file to destination. A full disk surfaces as InsufficientSpaceException, any other SQLite failure as IOException.</summary>
    public static void CopyTo(string database,string destination)
    {
        try {
            using var source=Connection(database,SqliteOpenMode.ReadOnly);
            using var copy=Connection(destination,SqliteOpenMode.ReadWriteCreate);
            source.Open(); copy.Open(); source.BackupDatabase(copy);
        } catch(SqliteException e) { throw SqliteFull.Normalize(e) ?? (Exception)new IOException(e.Message,e); }
    }
    private static SqliteConnection Connection(string path,SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder{DataSource=path,Mode=mode,Pooling=false}.ToString());
}
