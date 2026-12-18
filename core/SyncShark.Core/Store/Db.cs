using Microsoft.Data.Sqlite;
using System.Runtime.CompilerServices;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;
public sealed class Db : IAsyncDisposable, IDrivePreferences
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
    private volatile bool settingsDirty;
    private ILog? log;
    // Publish staged settings only when their transaction commits.
    private volatile SettingsFile settings = SettingsFile.Empty;
    /// <summary>The app setting: rename names Windows cannot use in Dropbox by itself.</summary>
    public bool FixWindowsNames => settings.FixWindowsNames;
    /// <summary>Returns the saved drive preferences by account.</summary>
    public IReadOnlyDictionary<string, DrivePreference>? Drives => settings.Drives;

    /// <summary>Persists or removes a drive preference for one account.</summary>
    public Task SetDriveAsync(string account, DrivePreference? preference, CancellationToken ct) => Write(c => {
        var drives = new Dictionary<string, DrivePreference>(c.Settings.Drives ?? new Dictionary<string, DrivePreference>());
        if (preference == null) drives.Remove(account); else drives[account] = preference.Validate();
        return c.Settings = c.Settings with { Drives = drives.Count == 0 ? null : drives };
    }, ct);

    /// <summary>After physical trim or empty, remove hints whose entry is no longer available.</summary>
    public Task PruneRecoveryAsync(IReadOnlySet<string> entries, CancellationToken ct) => Write(c =>
    {
        c.Connection.CreateFunction<string, bool>("retained", entry => { ct.ThrowIfCancellationRequested(); return entries.Contains(entry); });
        return c.Exec(SqlKey.PruneRecovery);
    }, ct);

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

    internal Task<PairDef> MigratePrimaryAsync(PairDef expected, CancellationToken ct) => Write(c =>
    {
        var stored = PairStore.One(c, expected.Id);
        if (stored.Roots != expected.Roots || !stored.SameEndpoints(expected)) throw new ChangedUnderneathException(expected.LocalRoot);
        var roots = stored.Roots! with { VolumeSerial = RootIds.AndroidPrimary };
        PairStore.SetRoots(c, stored.Id, roots, stored.LocalDriveType);
        return stored with { Roots = roots };
    }, ct);

    internal SettingsFile Settings => settings;
    internal StoreConnection Connect() => new(connectionString) { Committed = () => settings };
    // A store opened without the device's local files (checks and tools only) keeps the Windows rule.
    internal string LocalPath(string path) => localFiles?.LocalPath(path) ?? PathNames.NormalizeRelative(path);
    public static Task<Db> OpenAsync(string filePath, CancellationToken ct) => OpenAsync(filePath, ct, TimeProvider.System);
    /// <summary>Opens the store that records local names by the rules of <paramref name="localFiles"/>, the device's files, and reads its
    /// settings file; <paramref name="log"/> gets the line saying the settings file of a store that had one is missing.</summary>
    public static Task<Db> OpenAsync(string filePath, ILocalFiles localFiles, CancellationToken ct, ILog? log = null) => OpenAsync(filePath, ct, TimeProvider.System, localFiles, log);
    /// <summary>Opens existing state or settings; neither being present leaves the host without a store.</summary>
    public static async Task<Db?> OpenExistingAsync(string filePath, ILocalFiles localFiles, CancellationToken ct, ILog log)
    {
        var saved = SettingsFile.Read(SettingsFile.PathFor(filePath));
        if (saved == null)
        {
            try { File.GetAttributes(filePath); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }
        return await OpenAsync(filePath, ct, TimeProvider.System, localFiles, log, saved);
    }
    internal static Task<Db> OpenAsync(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles = null, ILog? log = null) =>
        OpenAsync(filePath, ct, clock, localFiles, log, SettingsFile.Read(SettingsFile.PathFor(filePath)));
    private static async Task<Db> OpenAsync(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles, ILog? log, SettingsFile? saved)
    {
        ct.ThrowIfCancellationRequested();
        var db = new Db(filePath, clock, localFiles) { log = log };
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
        else if (version is >= 1 and <= 6)
            Upgrade(c, clock);
        else if (version != 7)
            throw new InvalidDataException(Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, version.ToString())));
        c.Exec(SqlKey.RecoveryTable);
        c.Exec(SqlKey.OnlineOnlyIndex);
        c.Exec(SqlKey.NoticeReasonIndex);
        // Without the file, recover the definitions kept before version 5; later definitions exist only in the file.
        if (saved == null)
        {
            if (version >= 5) log?.Line(Text.Get(TextKey.SettingsFileMissing, (TextArg.Path, db.settingsPath)));
            saved = StoreUpgrade.Definitions(c);
            db.settingsDirty = saved.Pairs.Count > 0;
        }
        db.settings = saved;
        if (db.settingsDirty) await db.SaveSettings().ConfigureAwait(false);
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
        if (version == 4) { c.Exec(SqlKey.AddStateColumn); version = 5; }
        if (version == 5) { c.Exec(SqlKey.AddDriveTypeColumn); version = 6; }
        if (version == 6) c.Exec(SqlKey.AddNoticeMute);
        tx.Commit();
        c.Transaction = null;
    }

    internal async Task<T> Write<T>(Func<StoreConnection, Task<T>> run, CancellationToken ct, StoreConnection? existing = null, Action<T>? publish = null)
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
                if (!ReferenceEquals(c.Settings, saved))
                {
                    settings = c.Settings;
                    settingsDirty = true;
                    await SaveSettings().ConfigureAwait(false);
                }
                if (result is not null) publish?.Invoke(result);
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

    // Called under the write gate: a failed replacement leaves the latest committed snapshot pending.
    private async Task SaveSettings()
    {
        try { await settings.WriteAsync(settingsPath).ConfigureAwait(false); settingsDirty = false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Result(nameof(SaveSettings), e.GetType().Name); }
    }
    /// <summary>Retries a pending settings replacement on the host tick, including when every pair is paused.</summary>
    public async Task RetrySettingsAsync()
    {
        if (!settingsDirty) return;
        await gate.WaitAsync().ConfigureAwait(false);
        try { if (settingsDirty) await SaveSettings().ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    internal Task<T> Write<T>(Func<StoreConnection, T> run, CancellationToken ct, Action<T>? publish = null) =>
        Write<T>(c => Task.FromResult(run(c)), ct, publish: publish);
    /// <summary>Returns true only when the settings snapshot containing this choice was persisted.</summary>
    public async Task<bool> SetFixWindowsNamesAsync(bool on, CancellationToken ct)
    {
        var snapshot = await Write(c => c.Settings = c.Settings with { FixWindowsNames = on }, ct).ConfigureAwait(false);
        return !settingsDirty && ReferenceEquals(settings, snapshot);
    }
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
