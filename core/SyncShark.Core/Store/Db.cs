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
    private ILog? log;
    // Publish staged settings only when their transaction commits.
    private volatile SettingsFile settings = SettingsFile.Empty;
    /// <summary>The app setting: rename names Windows cannot use in Dropbox by itself.</summary>
    public bool FixWindowsNames => settings.FixWindowsNames;
    /// <summary>One committed snapshot, including the appearance choices left unset on older installations.</summary>
    public AppSettings AppSettings {
        get {
            var s = settings;
            return new(s.FixWindowsNames, s.Drives, s.Theme, s.StatusIcons, s.RecycleBinTrimDays);
        }
    }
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
    /// <summary>Opens the store with the device's local name rules and reports any interrupted save.</summary>
    public static Task<Db> OpenAsync(string filePath, ILocalFiles localFiles, CancellationToken ct, ILog? log = null) => OpenAsync(filePath, ct, TimeProvider.System, localFiles, log);
    /// <summary>Opens existing state or settings; neither being present leaves the host without a store.</summary>
    public static Task<Db?> OpenExistingAsync(string filePath, ILocalFiles localFiles, CancellationToken ct, ILog log) =>
        Task.FromResult(Open(filePath, ct, TimeProvider.System, localFiles, log, existingOnly: true));
    internal static Task<Db> OpenAsync(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles = null, ILog? log = null) =>
        Task.FromResult(Open(filePath, ct, clock, localFiles, log, existingOnly: false)!);
    private static Db? Open(string filePath, CancellationToken ct, TimeProvider clock, ILocalFiles? localFiles, ILog? log, bool existingOnly)
    {
        ct.ThrowIfCancellationRequested();
        var db = new Db(filePath, clock, localFiles) { log = log };
        SettingsFile? saved = null;
        bool missing = false;
        try { File.GetAttributes(filePath); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            missing = true;
            saved = SettingsFile.Read(db.settingsPath);
            if (existingOnly && saved == null) return null;
        }
        using var c = db.Connect();
        var version = (long)c.Scalar(SqlKey.Version)!;
        if (version is < 0 or > 7)
            throw new InvalidDataException(Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, version.ToString())));
        if (!missing) saved = SettingsFile.Read(db.settingsPath);
        if (version is > 0 and < 5 && saved == null && (long)c.Scalar(SqlKey.HasLegacyDefinitions)! != 0)
            throw new InvalidDataException(Text.Get(TextKey.SettingsFileMissing, (TextArg.Path, db.settingsPath)));
        if (version == 0) CreateSchema(c, missing ? saved?.SaveTimestamp : null);
        else if (version is >= 1 and <= 6)
            Upgrade(c, clock);
        c.Exec(SqlKey.RecoveryTable);
        c.Exec(SqlKey.OnlineOnlyIndex);
        c.Exec(SqlKey.NoticeReasonIndex);
        if (version != 0) c.Exec(SqlKey.CreateSettingsSave);
        var stamp = (string?)c.Scalar(SqlKey.SettingsSaveTimestamp);
        db.settings = SettingsFile.Recover(db.settingsPath, saved, stamp, log);
        if (version >= 5 && saved == null && stamp == null && (long)c.Scalar(SqlKey.HasLegacyDefinitions)! != 0)
            throw new InvalidDataException(Text.Get(TextKey.SettingsFileMissing, (TextArg.Path, db.settingsPath)));
        return db;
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
        tx.Commit();
        c.Transaction = null;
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
        // Retain the old columns, but only migrate sync state.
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
                if (ReferenceEquals(c.Settings, saved)) tx.Commit();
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
        }
        catch (Exception error) when (error is not (OutOfMemoryException or ItemFailedException))
        {
            throw RollbackSettings(c, tx, replaced, error);
        }
        try { tx.Commit(); }
        catch (SqliteException error) { throw new ItemFailedException(settingsPath, TextKey.RequestFailed, error); }
        settings = candidate;
        SettingsFile.Confirm(settingsPath, log);
    }

    private ItemFailedException RollbackSettings(StoreConnection c, SqliteTransaction tx, bool replaced, Exception error)
    {
        try
        {
            tx.Rollback();
            c.Transaction = null;
            if (replaced) SettingsFile.Restore(settingsPath);
        }
        catch (Exception rollback) when (rollback is not OutOfMemoryException)
        { return new(settingsPath, TextKey.RequestFailed, rollback); }
        log.Result(nameof(CommitSettings), error.GetType().Name);
        // The unacknowledged feed page or unrecorded action owns retry, not the settings file.
        if (c.SettingsSources != null)
            foreach (var (pair, key) in c.SettingsSources)
                if (c.Find(pair, key)?.LastError != nameof(TextKey.SettingsSaveFailed))
                    c.Exec(SqlKey.SetNotice, ("p", pair), ("k", key), ("note", nameof(TextKey.SettingsSaveFailed)));
        return new(settingsPath, TextKey.SettingsSaveFailed, error);
    }

    internal Task<T> Write<T>(Func<StoreConnection, T> run, CancellationToken ct, Action<T>? publish = null) =>
        Write<T>(c => Task.FromResult(run(c)), ct, publish: publish);
    /// <summary>Commits the four app settings together with any newly actionable name notices.</summary>
    public Task SetAppSettingsAsync(bool fixWindowsNames, ThemeMode? theme, StatusIconStyle? statusIcons, int? recycleBinTrimDays,
        CancellationToken ct, IEnumerable<string>? turnedOn = null) => Write(c => {
        var next = c.Settings with { FixWindowsNames = fixWindowsNames, Theme = theme,
            StatusIcons = statusIcons, RecycleBinTrimDays = recycleBinTrimDays };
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

    public ValueTask DisposeAsync()
    {
        observed.Dispose();
        gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
