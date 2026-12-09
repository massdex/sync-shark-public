using Microsoft.Data.Sqlite;
using System.Runtime.CompilerServices;
using SyncShark.Core.Contracts;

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
    private readonly string settingsPath;
    // The settings in use, as the settings file last saved holds them; a write stages its changes on its connection until then.
    private volatile SettingsFile settings = SettingsFile.Empty;
    /// <summary>The app setting: rename names Windows cannot use in Dropbox by itself.</summary>
    public bool FixWindowsNames => settings.FixWindowsNames;

    internal long NowMs => clock.GetUtcNow().ToUnixTimeMilliseconds();

    private Db(string path, TimeProvider clock, ILocalFiles? localFiles)
    {
        (this.clock, this.localFiles, settingsPath) = (clock, localFiles, SettingsFile.PathFor(path));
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

    internal SettingsFile Settings => settings;
    internal StoreConnection Connect() => new(connectionString) { Committed = () => settings };
    // A store opened without the device's local files (checks and tools only) keeps the Windows rule.
    internal string LocalPath(string path) => localFiles?.LocalPath(path) ?? PathNames.NormalizeRelative(path);
    public static Task<Db> OpenAsync(string filePath, CancellationToken ct) => OpenAsync(filePath, ct, TimeProvider.System);
    /// <summary>Opens the store that records local names by the rules of <paramref name="localFiles"/>, the device's files, and reads its
    /// settings file; <paramref name="log"/> gets the line saying the settings file of a store that had one is missing.</summary>
    public static Task<Db> OpenAsync(string filePath, ILocalFiles localFiles, CancellationToken ct, ILog? log = null) => OpenAsync(filePath, ct, TimeProvider.System, localFiles, log);
    internal static async Task<Db> OpenAsync(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles = null, ILog? log = null)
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
        else if (version is >= 1 and <= 4)
            Upgrade(c, clock);
        else if (version != 5)
            throw new InvalidDataException(Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, version.ToString())));
        c.Exec(SqlKey.OnlineOnlyIndex);
        c.Exec(SqlKey.NoticeReasonIndex);
        // An upgraded store, a missing file or the app settings saved before pairs moved here: the definitions come from the database's copy
        // made before version 5. That copy is never written again, so a pair added or changed since comes back only from the file.
        var saved = SettingsFile.Read(db.settingsPath, version < 5);
        if (saved is null or { Version: 0 } || version is >= 1 and <= 4)
        {
            if (saved == null && version == 5) log?.Line(Text.Get(TextKey.SettingsFileMissing, (TextArg.Path, db.settingsPath)));
            var copied = StoreUpgrade.Definitions(c, saved?.FixWindowsNames == true);
            if (saved != null || copied.Pairs.Count > 0) await copied.WriteAsync(db.settingsPath);
            saved = copied;
        }
        db.settings = saved;
        return db;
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
        if (version == 3) { c.Exec(SqlKey.MarkFirstSynced); c.Exec(SqlKey.PauseDisabledPairs); version = 4; }
        // The definition columns stay as they are, as the source the settings file is made from; the sync state moves to its own column.
        if (version == 4) c.Exec(SqlKey.AddStateColumn);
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
            c.Unstage();
            var saved = c.Settings;
            try
            {
                var result = await run(c).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                tx.Commit();
                // The file follows the commit, and the settings in use follow the file, so a failed save leaves them as they were and a retry
                // makes the change again. A crash between the commit and the file leaves the file one change behind, an accepted limit.
                if (!ReferenceEquals(c.Settings, saved))
                {
                    await c.Settings.WriteAsync(settingsPath).ConfigureAwait(false);
                    settings = c.Settings;
                }
                return result;
            }
            finally
            {
                c.DueAt = null;
                c.Transaction = null;
                c.Unstage();
            }
        }
        catch (Exception e) when (SqliteFull.Normalize(e) is { } full) { throw full; }
        finally
        {
            gate.Release();
        }
    }

    internal Task<T> Write<T>(Func<StoreConnection, T> run, CancellationToken ct) => Write<T>(c => Task.FromResult(run(c)), ct);
    /// <summary>Saves the app setting that renames names Windows cannot use in Dropbox by itself.</summary>
    public Task SetFixWindowsNamesAsync(bool on, CancellationToken ct) => Write(c => c.Settings = c.Settings with { FixWindowsNames = on }, ct);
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
