using Microsoft.Data.Sqlite;
using System.Runtime.CompilerServices;

namespace SyncShark.Core.Store;
/// <summary>The database file with the settings file beside it: opens, creates and upgrades them, and commits one write at a time.</summary>
public sealed class Db : IAsyncDisposable, IDrivePreferences
{
    /// <summary>The store version this program writes; schema.sql and the last upgrade step set the same one.</summary>
    internal const int CurrentVersion = 8;
    // Older stores hold the pair definitions themselves; no supported app wrote one.
    private const int OldestVersion = 5;
    internal const string SchemaResource = "SyncShark.Store.schema.sql";
    private readonly SemaphoreSlim gate = new(1);
    private readonly string connectionString;
    private readonly ObservedStore observed;
    /// <summary>What each side was last seen to hold, and where reading its changes goes on.</summary>
    public IObservedStore Observed => observed;
    /// <summary>What both sides last agreed on, and the results of the work on it.</summary>
    public IBaseStore Base { get; }
    /// <summary>The pairs with their rules, first syncs, removals and notices.</summary>
    public IPairStore Pairs { get; }
    /// <summary>What the pairs' notices are, and how many.</summary>
    public NoticeStore Notices { get; }

    private readonly TimeProvider clock;
    private readonly ILocalFiles? localFiles;
    private readonly string settingsPath;
    internal ILog? Log { get; private set; }
    // Publish staged settings only when their transaction commits.
    private volatile SettingsFile settings = SettingsFile.Empty;
    /// <summary>The app setting: rename names Windows cannot use in Dropbox by itself.</summary>
    public bool FixWindowsNames => settings.FixWindowsNames;
    /// <summary>One committed snapshot, including the appearance choices left unset on older installations.</summary>
    public AppSettings AppSettings => settings.App();
    /// <summary>Returns the saved drive preferences by account.</summary>
    public IReadOnlyDictionary<string, DrivePreference>? Drives => settings.Drives;

    /// <summary>Persists or removes a drive preference for one account.</summary>
    public Task SetDriveAsync(string account, DrivePreference? preference, CancellationToken ct) => Write(c => {
        preference = preference?.Validate();
        if (c.Settings.Drives?.GetValueOrDefault(account) == preference) return c.Settings;
        var drives = new Dictionary<string, DrivePreference>(c.Settings.Drives ?? new Dictionary<string, DrivePreference>());
        if (preference == null) drives.Remove(account); else drives[account] = preference;
        return c.Settings = c.Settings with { Drives = drives.Count == 0 ? null : drives };
    }, ct);

    /// <summary>After physical trim or empty, remove hints whose entry is no longer available.</summary>
    public Task PruneRecoveryAsync(Func<string, bool> retained, CancellationToken ct) => Write(c =>
    {
        c.Connection.CreateFunction<string, bool>("retained", entry => { ct.ThrowIfCancellationRequested(); return retained(entry); });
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
        Notices = new NoticeStore(this);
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
    // One read sees the rows and settings of one commit: its snapshot and settings are taken under the gate, then the gate is released
    // so a write started by a read callback cannot wait on it.
    internal T Read<T>(Func<StoreConnection, T> run, CancellationToken ct)
    {
        gate.Wait(ct);
        StoreConnection? c = null;
        SqliteTransaction? tx = null;
        try
        {
            c = Connect();
            tx = c.Connection.BeginTransaction(deferred: true);
            c.Transaction = tx;
            c.Scalar(SqlKey.SettingsSaveTimestamp);
            c.Settings = settings;
        }
        catch
        {
            c?.Dispose();
            gate.Release();
            throw;
        }
        gate.Release();
        var connection = c!;
        var transaction = tx!;
        try { return run(connection); }
        finally
        {
            transaction.Dispose();
            connection.Dispose();
        }
    }
    // A store opened without the device's local files (checks and tools only) keeps the Windows rule.
    internal string LocalPath(string path) => localFiles?.LocalPath(path) ?? PathNames.NormalizeRelative(path);
    /// <summary>Opens or creates the store without a device, for checks and tools.</summary>
    public static Task<Db> OpenAsync(string filePath, CancellationToken ct) => OpenAsync(filePath, ct, TimeProvider.System);
    /// <summary>Opens the store with the device's local name rules and reports any interrupted save.</summary>
    public static Task<Db> OpenAsync(string filePath, ILocalFiles localFiles, CancellationToken ct, ILog? log = null) => OpenAsync(filePath, ct, TimeProvider.System, localFiles, log);
    /// <summary>True when a startup read could not open or grow the database or its side files, not necessarily for lack of space.</summary>
    public static bool CanRetryStartup(Exception error) => error is
        InsufficientSpaceException { InnerException: SqliteException { SqliteErrorCode: SQLitePCL.raw.SQLITE_FULL } } or
        SqliteException { SqliteErrorCode: SQLitePCL.raw.SQLITE_FULL or SQLitePCL.raw.SQLITE_CANTOPEN } or
        SqliteException { SqliteExtendedErrorCode: SQLitePCL.raw.SQLITE_IOERR_TRUNCATE or SQLitePCL.raw.SQLITE_IOERR_SHMOPEN or SQLitePCL.raw.SQLITE_IOERR_SHMSIZE };

    /// <summary>Opens existing state or settings; neither being present leaves the host without a store.</summary>
    public static Task<Db?> OpenExistingAsync(string filePath, ILocalFiles localFiles, CancellationToken ct, ILog log) =>
        Task.FromResult(Open(filePath, ct, TimeProvider.System, localFiles, log, existingOnly: true));
    internal static Task<Db> OpenAsync(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles = null, ILog? log = null) =>
        Task.FromResult(Open(filePath, ct, clock, localFiles, log, existingOnly: false)!);
    private static Db? Open(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles, ILog? log, bool existingOnly)
    {
        ct.ThrowIfCancellationRequested();
        var db = new Db(filePath, clock, localFiles) { Log = log };
        SettingsFile? saved = null;
        try { File.GetAttributes(filePath); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            saved = SettingsFile.Read(db.settingsPath);
            if (existingOnly && saved == null) return null;
        }
        try
        {
            using var c = db.Connect();
            var version = (long)c.Scalar(SqlKey.Version)!;
            if (version is < 0 or > 0 and < OldestVersion or > CurrentVersion)
                throw new InvalidDataException(Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, version.ToString())));
            saved ??= SettingsFile.Read(db.settingsPath);
            if (version == 0) CreateSchema(c, saved?.SaveTimestamp);
            else if (version < CurrentVersion) Upgrade(c);
            c.Exec(SqlKey.RecoveryTable);
            c.Exec(SqlKey.OnlineOnlyIndex);
            c.Exec(SqlKey.RemoteReplacedIndex);
            c.Exec(SqlKey.NoticeReasonIndex);
            if (version != 0) c.Exec(SqlKey.CreateSettingsSave);
            var stamp = (string?)c.Scalar(SqlKey.SettingsSaveTimestamp);
            db.settings = SettingsFile.Recover(db.settingsPath, saved, stamp, log);
            if (saved == null && stamp == null && c.Scalar(SqlKey.ListPairs) != null)
                throw new InvalidDataException(Text.Get(TextKey.SettingsFileMissing, (TextArg.Path, db.settingsPath)));
            return db;
        }
        catch (Exception e) when (SqliteFull.Normalize(e) is { } full) { throw full; }
    }

    private static void CreateSchema(StoreConnection c, string? initial)
    {
        c.Exec(SqlKey.Wal);
        c.Exec(SqlKey.DurableCommit);
        using var stream = typeof(Db).Assembly.GetManifestResourceStream(SchemaResource) ?? throw new InvalidDataException(SchemaResource);
        using var reader = new StreamReader(stream);
        using var tx = c.Connection.BeginTransaction();
        using var cmd = c.Connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = reader.ReadToEnd();
        cmd.ExecuteNonQuery();
        c.Transaction = tx;
        c.Exec(SqlKey.CreateSettingsSave);
        if (initial != null) c.Exec(SqlKey.SetSettingsSaveTimestamp, ("v", initial));
        Commit(c, tx);
        c.Transaction = null;
    }

    // Brings an older store to the current version in one transaction; a store another process upgraded meanwhile is left as it is.
    private static void Upgrade(StoreConnection c)
    {
        using var tx = c.Connection.BeginTransaction();
        c.Transaction = tx;
        var version = (long)c.Scalar(SqlKey.Version)!;
        if (version == 5) { c.Exec(SqlKey.AddDriveTypeColumn); version = 6; }
        if (version == 6) { c.Exec(SqlKey.AddNoticeMute); version = 7; }
        if (version == 7) c.Exec(SqlKey.AddMissed);
        Commit(c, tx);
        c.Transaction = null;
    }

    internal async Task<T> Write<T>(Func<StoreConnection, Task<T>> run, CancellationToken ct, StoreConnection? existing = null, Action<T>? publish = null)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var owned = existing is null ? Connect() : null;
            var c = existing ?? owned!;
            c.Exec(SqlKey.DurableCommit);
            using var tx = c.Connection.BeginTransaction();
            c.Transaction = tx;
            var now = clock.GetUtcNow();
            c.DueAt = now.ToUnixTimeMilliseconds();
            c.Unstage();
            var saved = c.Settings;
            try
            {
                var result = await run(c).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (ReferenceEquals(c.Settings, saved)) Commit(c, tx);
                else await CommitSettings(c, tx, saved, now.UtcDateTime).ConfigureAwait(false);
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
        finally { gate.Release(); }
    }

    private async Task CommitSettings(StoreConnection c, SqliteTransaction tx, SettingsFile saved, DateTime now)
    {
        var stamp = now.ToString(LogLine.TimestampFormat, System.Globalization.CultureInfo.InvariantCulture);
        var candidate = c.Settings with { SaveTimestamp = stamp };
        bool replaced = false;
        try
        {
            if (stamp == saved.SaveTimestamp) throw new IOException(nameof(SettingsFile.SaveTimestamp));
            await candidate.ReplaceAsync(settingsPath, saved).ConfigureAwait(false);
            replaced = true;
            c.Exec(SqlKey.SetSettingsSaveTimestamp, ("v", stamp));
            Commit(c, tx);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Android's directory sync fails after its rename; the backup then already holds the committed settings.
            throw RollbackSettings(c, tx, replaced || error is ItemFailedException ? candidate : null, error);
        }
        settings = candidate;
        SettingsFile.Confirm(settingsPath, Log);
    }

    private static void Commit(StoreConnection c, SqliteTransaction tx)
    {
        try { tx.Commit(); }
        catch (SqliteException)
        {
            // SQLite ends the transaction itself on a full disk. The driver's rollback then fails and, on dispose, would replace this error.
            if (SQLitePCL.raw.sqlite3_get_autocommit(c.Connection.Handle!) != 0)
                try { tx.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private Exception RollbackSettings(StoreConnection c, SqliteTransaction tx, SettingsFile? live, Exception error)
    {
        try
        {
            if (tx.Connection != null) tx.Rollback();
            c.Transaction = null;
            if (live != null) settings = SettingsFile.Recover(settingsPath, live, (string?)c.Scalar(SqlKey.SettingsSaveTimestamp), null);
        }
        catch (Exception rollback) when (rollback is not OutOfMemoryException)
        {
            Log.Result(nameof(CommitSettings), error.GetType().Name, error: error);
            return new ItemFailedException(settingsPath, TextKey.RequestFailed, new AggregateException(error, rollback));
        }
        Log.Result(nameof(CommitSettings), error.GetType().Name);
        if (SqliteFull.Normalize(error) is { } full) return full;
        // The unacknowledged feed page or unrecorded action owns retry, not the settings file.
        if (c.SettingsSources != null)
            foreach (var (pair, key) in c.SettingsSources)
                if (c.Find(pair, key)?.LastError != nameof(TextKey.SettingsSaveFailed))
                    c.Exec(SqlKey.SetNotice, ("p", pair), ("k", key), ("note", nameof(TextKey.SettingsSaveFailed)));
        return new ItemFailedException(settingsPath, TextKey.SettingsSaveFailed, error);
    }

    internal Task<T> Write<T>(Func<StoreConnection, T> run, CancellationToken ct, Action<T>? publish = null) =>
        Write<T>(c => Task.FromResult(run(c)), ct, publish: publish);
    /// <summary>Commits app settings together with any newly actionable name notices; a null choice keeps the saved one.</summary>
    public Task SetAppSettingsAsync(bool fixWindowsNames, ThemeMode? theme, StatusIconStyle? statusIcons, int? recycleBinTrimDays,
        CancellationToken ct, IEnumerable<string>? turnedOn = null, bool? mobileData = null, bool? pinFilesHeader = null, bool? magicCapsule = null,
        string? deviceName = null) => Write(c => {
        var next = c.Settings with { FixWindowsNames = fixWindowsNames, Theme = theme ?? c.Settings.Theme, StatusIcons = statusIcons ?? c.Settings.StatusIcons,
            RecycleBinTrimDays = recycleBinTrimDays ?? c.Settings.RecycleBinTrimDays, MobileData = mobileData ?? c.Settings.MobileData,
            PinFilesHeader = pinFilesHeader ?? c.Settings.PinFilesHeader, MagicCapsule = magicCapsule ?? c.Settings.MagicCapsule,
            DeviceName = deviceName ?? c.Settings.DeviceName };
        if (next == c.Settings) return c.Settings;
        c.Settings = next;
        foreach (var id in turnedOn ?? []) PairStore.NameNoticesDue(c, id);
        return c.Settings;
    }, ct);
    internal async IAsyncEnumerable<T> Stream<T>(SqlKey sql, Func<SqliteDataReader, T> map, (string, object? )[] args, [EnumeratorCancellation] CancellationToken ct)
    {
        using var c = Connect();
        using var cmd = c.Cmd(sql, args);
        using var rows = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await rows.ReadAsync(ct).ConfigureAwait(false))
            yield return map(rows);
    }

    /// <summary>Ends the store; every write opens and closes its own connection.</summary>
    public ValueTask DisposeAsync()
    {
        observed.Dispose();
        gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
