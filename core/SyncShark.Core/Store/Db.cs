using Microsoft.Data.Sqlite;
using System.Runtime.CompilerServices;

namespace SyncShark.Core.Store;
public sealed class Db : IAsyncDisposable
{
    internal const string SchemaResource = "SyncShark.Store.schema.sql";
    private readonly SemaphoreSlim gate = new(1);
    private readonly string connectionString;
    private readonly ObservedStore observed;
    public IObservedStore Observed => observed;
    public IBaseStore Base { get; }
    public IPairStore Pairs { get; }

    private readonly TimeProvider clock;
    private readonly ILocalFiles? localFiles;

    internal long NowMs => clock.GetUtcNow().ToUnixTimeMilliseconds();

    private Db(string path, TimeProvider clock, ILocalFiles? localFiles)
    {
        (this.clock, this.localFiles) = (clock, localFiles);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false
        }.ToString();
        observed = new ObservedStore(this);
        Base = new BaseStore(this);
        Pairs = new PairStore(this);
    }

    internal StoreConnection Connect() => new(connectionString);
    // Only the Windows host opens its existing store before it has built its local files, so that store keeps the Windows rule.
    internal string LocalPath(string path) => localFiles?.LocalPath(path) ?? PathNames.NormalizeRelative(path);
    public static Task<Db> OpenAsync(string filePath, CancellationToken ct) => OpenAsync(filePath, ct, TimeProvider.System);
    /// <summary>Opens the store that records local names by the rules of <paramref name="localFiles"/>, the device's files.</summary>
    public static Task<Db> OpenAsync(string filePath, ILocalFiles localFiles, CancellationToken ct) => OpenAsync(filePath, ct, TimeProvider.System, localFiles);
    internal static Task<Db> OpenAsync(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles = null)
    {
        ct.ThrowIfCancellationRequested();
        var db = new Db(filePath, clock, localFiles);
        using var c = db.Connect();
        var version = (long)c.Scalar(SqlKey.Version)!;
        if (version == 0)
        {
            c.Exec(SqlKey.Wal);
            using var stream = typeof(Db).Assembly.GetManifestResourceStream(SchemaResource) ?? throw new InvalidDataException(SchemaResource);
            using var reader = new StreamReader(stream);
            using var tx = c.Connection.BeginTransaction();
            using var cmd = c.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = reader.ReadToEnd();
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        else if (version is 1 or 2 or 3)
            Upgrade(c, clock);
        else if (version != 4)
            throw new InvalidDataException(Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, version.ToString())));
        c.Exec(SqlKey.OnlineOnlyIndex);
        c.Exec(SqlKey.NoticeReasonIndex);
        return Task.FromResult(db);
    }

    // Brings an older store to the current version in one transaction; a store another process upgraded meanwhile is left as it is.
    private static void Upgrade(StoreConnection c, TimeProvider clock)
    {
        using var tx = c.Connection.BeginTransaction();
        c.Transaction = tx;
        var version = (long)c.Scalar(SqlKey.Version)!;
        if (version == 1)
        {
            if (c.Scalar(SqlKey.DueIndexSql) is null) c.Exec(SqlKey.DueIndexUpgrade);
            c.Exec(SqlKey.UpgradeLocalCloud);
            version = 2;
        }
        if (version == 2)
        {
            StoreUpgrade.ToVersion3(c, clock.GetUtcNow());
            version = 3;
        }
        // A pair once switched off is paused: one flag stops a pair. A pair that has ever synced (none pending, or any item or cursor) has completed one.
        if (version == 3) { c.Exec(SqlKey.MarkFirstSynced); c.Exec(SqlKey.PauseDisabledPairs); }
        tx.Commit();
        c.Transaction = null;
    }

    internal async Task<T> Write<T>(Func<StoreConnection, Task<T>> run, CancellationToken ct, StoreConnection? existing = null)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var owned = existing is null ? Connect() : null;
            var c = existing ?? owned!;
            using var tx = c.Connection.BeginTransaction();
            c.Transaction = tx;
            c.DueAt = NowMs;
            try
            {
                var result = await run(c).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                tx.Commit();
                return result;
            }
            finally
            {
                c.DueAt = null;
                c.Transaction = null;
            }
        }
        catch (Exception e) when (SqliteFull.Normalize(e) is { } full) { throw full; }
        finally
        {
            gate.Release();
        }
    }

    internal Task<T> Write<T>(Func<StoreConnection, T> run, CancellationToken ct) => Write<T>(c => Task.FromResult(run(c)), ct);
    internal async IAsyncEnumerable<T> Stream<T>(SqlKey sql, Func<SqliteDataReader, T> map, (string, object? )[] args, [EnumeratorCancellation] CancellationToken ct)
    {
        using var c = Connect();
        using var cmd = c.Cmd(sql, args);
        using var rows = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await rows.ReadAsync(ct).ConfigureAwait(false))
            yield return map(rows);
    }

    public ValueTask DisposeAsync()
    {
        observed.Dispose();
        gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
