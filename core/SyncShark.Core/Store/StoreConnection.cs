using Microsoft.Data.Sqlite;

namespace SyncShark.Core.Store;

internal sealed class StoreConnection : IDisposable
{
    internal SqliteConnection Connection { get; }
    internal SqliteTransaction? Transaction { get; set; }

    // All work made due by one atomic write becomes visible together.
    internal long? DueAt { get; set; }

    private SettingsFile? staged;
    /// <summary>The store's committed settings, read at each use so a long-lived connection sees the latest.</summary>
    internal Func<SettingsFile> Committed { get; init; } = () => SettingsFile.Empty;
    /// <summary>The settings this connection reads pairs with: a write's staged changes until its commit ends, otherwise the committed ones.</summary>
    internal SettingsFile Settings { get => staged ?? Committed(); set => staged = value; }
    /// <summary>Drops a write's staged settings.</summary>
    internal void Unstage() { staged = null; SettingsSources = null; }
    /// <summary>Item keys responsible for this write's staged settings, for the ordinary item notice after rollback.</summary>
    internal HashSet<(string Pair, string Key)>? SettingsSources { get; set; }

    internal StoreConnection(string configuration)
    {
        Connection = new(configuration);
        Connection.Open();
    }

    internal SqliteCommand Cmd(SqlKey key, params (string, object? )[] args)
    {
        var cmd = Connection.CreateCommand();
        cmd.Transaction = Transaction;
        cmd.CommandText = Sql.Get(key);
        if (DueAt is long due) Bind(cmd, "due", due);
        foreach (var(name, value)in args)
            Bind(cmd, name, value);
        return cmd;
    }

    internal static void Bind(SqliteCommand cmd, string name, object? value) => cmd.Parameters.AddWithValue("$" + name, value ?? DBNull.Value);
    internal int Exec(SqlKey key, params (string, object? )[] args)
    {
        using var cmd = Cmd(key, args);
        return cmd.ExecuteNonQuery();
    }

    internal object? Scalar(SqlKey key, params (string, object? )[] args)
    {
        using var cmd = Cmd(key, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    internal List<T> Rows<T>(SqlKey key, Func<SqliteDataReader, T> map, params (string, object? )[] args)
    {
        using var cmd = Cmd(key, args);
        return Rows(cmd, map);
    }

    // A command that is asked again with other values keeps its prepared statement; preparing it takes far longer than running it for one row.
    internal List<T> Rows<T>(SqliteCommand cmd, Func<SqliteDataReader, T> map, params (string, object? )[] args)
    {
        foreach (var (name, value) in args)
            cmd.Parameters["$" + name].Value = value ?? DBNull.Value;
        using var r = cmd.ExecuteReader();
        var rows = new List<T>();
        while (r.Read())
            rows.Add(map(r));
        return rows;
    }

    internal static string? Str(SqliteDataReader r, string name) => r[name] as string;
    internal static long? Num(SqliteDataReader r, string name) => r[name] as long? ;
    // For files, every stored cloud bit except kept and reparse marks a pointer or a pending release.
    internal const int OnlineFileMask = (int)(LocalFacts.CloudMask & ~(LocalFacts.Pinned | FileAttributes.ReparsePoint));
    internal static ItemRow Row(SqliteDataReader r) => new(
        (string)r["key"], (string)r["path"], Str(r, "local_name"), Str(r, "remote_name"),
        Num(r, "local_exists") == 1
            ? new(Num(r, "local_is_folder") == 1, Num(r, "local_file_id") ?? 0, Num(r, "local_size") ?? -1, Num(r, "local_mtime") ?? 0,
                (FileAttributes)(long)r["local_cloud"])
            : null,
        Num(r, "remote_exists") == 1
            ? new(Num(r, "remote_is_folder") == 1, Str(r, "remote_id") ?? string.Empty, Str(r, "remote_rev"), Str(r, "remote_hash"),
                Num(r, "remote_size") ?? -1, Num(r, "remote_modified") ?? 0)
            : null,
        Num(r, "base_exists") == 1
            ? new(Num(r, "base_is_folder") == 1, Num(r, "base_local_file_id"), Num(r, "base_local_size"), Num(r, "base_local_mtime"),
                Str(r, "base_remote_id"), Str(r, "base_remote_rev"), Str(r, "base_remote_hash"),
                Num(r, "base_remote_size"), Num(r, "base_remote_modified"), Num(r, "base_missed") == 1)
            : null,
        checked((int)(long)r["tries"]), Str(r, "last_error"));
    internal static void Facts(SqliteCommand cmd, LocalFacts? l, RemoteFacts? r, string? ln, string? rn, string prefix = "")
    {
        void Add(string n, object? v) => Bind(cmd, prefix + n, v);
        Add("local_name", ln);
        Add("local_exists", l != null);
        Add("local_is_folder", l?.IsFolder == true);
        Add("local_file_id", l?.FileId);
        Add("local_size", l?.Size);
        Add("local_mtime", l?.MtimeTicks);
        Add("local_cloud", (int)(l?.Cloud ?? default));
        Add("remote_name", rn);
        Add("remote_exists", r != null);
        Add("remote_is_folder", r?.IsFolder == true);
        Add("remote_id", r?.Id);
        Add("remote_rev", r?.Rev);
        Add("remote_hash", r?.Hash);
        Add("remote_size", r?.Size);
        Add("remote_modified", r?.Modified);
    }

    // SQLite orders keys by their UTF-8 bytes, which is code-point order. UTF-16 ordinal order differs only where a surrogate meets a
    // unit from U+E000 up, so those units are moved to their code-point places before the one comparison.
    internal static int KeyOrder(string a, string b)
    {
        var i = a.AsSpan().CommonPrefixLength(b.AsSpan());
        if (i == a.Length || i == b.Length) return a.Length.CompareTo(b.Length);
        // The Unicode Standard, ch. 3, D71 and D73: surrogate code units are U+D800..U+DFFF; U+E000..U+FFFF are the units above them.
        const char FirstSurrogate = '\uD800', AboveSurrogates = '\uE000';
        // Units from U+E000 drop by the surrogate count and surrogates rise by the count of units from U+E000, swapping the two blocks.
        const int Surrogates = AboveSurrogates - FirstSurrogate, UnitsAbove = char.MaxValue + 1 - AboveSurrogates;
        static int Unit(char u) => u >= AboveSurrogates ? u - Surrogates : u >= FirstSurrogate ? u + UnitsAbove : u;
        return Unit(a[i]).CompareTo(Unit(b[i]));
    }
    internal IEnumerable<Notice> Appeared(PairDef pair)
    {
        foreach (var rule in pair.Rules.Exclusions)
            if (rule.Kept != Kept.Both
                && Rows(SqlKey.UnmutedRow, Row, ("p", pair.Id), ("k", PathNames.Key(rule.Path))).SingleOrDefault() is { } root
                && rule.AppearanceReason(root) is { } reason)
                yield return new(pair.Id, rule.Path, reason, null, 0, 0, root,
                    root.Local?.IsFolder ?? root.Remote?.IsFolder ?? root.Base?.IsFolder ?? false);
    }
    internal static Notice ReadNotice(SqliteDataReader r)
    {
        var (reason, detail) = SavedNotice.Read(r.GetString(2));
        return new Notice(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), reason!, detail, r.GetInt32(3), r.GetInt64(4), IsFolder: Num(r, "is_folder") == 1);
    }
    internal ItemRow? Find(string p, string k) => Rows(SqlKey.ReadRow, Row, ("p", p), ("k", k)).SingleOrDefault();
    internal ItemRow? VisibleNotice(string pairId, string path) =>
        Rows(SqlKey.VisibleNoticeRow, Row, ("p", pairId), ("k", PathNames.Key(path))).SingleOrDefault();
    internal (Func<string, ItemRow?> Find, Func<string, ItemRow?> Visible, Action<IEnumerable<string>> Load) Lookup(string pairId)
    {
        Dictionary<string, (ItemRow? Row, bool Visible)>? rows = null;
        void Load(IEnumerable<string> keys)
        {
            // The snapshot is one read transaction: every key the preview reads from here on, loaded now or later, sees the same commit.
            Transaction ??= Connection.BeginTransaction(deferred: true);
            rows ??= new(StringComparer.Ordinal);
            var asked = keys.Where(k => !rows.ContainsKey(k)).Distinct(StringComparer.Ordinal).ToArray();
            if (asked.Length == 0) return;
            foreach (var key in asked) rows[key] = (null, false);
            foreach (var read in Read(asked)) rows[read.Row!.Key] = read;
        }
        IEnumerable<(ItemRow? Row, bool Visible)> Read(string[] keys) =>
            Rows(SqlKey.ReadRows, r => ((ItemRow?)Row(r), r.GetBoolean(r.GetOrdinal("unignored"))), ("p", pairId), ("keys", System.Text.Json.JsonSerializer.Serialize(keys)));
        (ItemRow? Row, bool Visible) Snapshot(string key)
        {
            if (rows!.TryGetValue(key, out var hit)) return hit;
            Load([key]);
            return rows[key];
        }
        return (key => rows == null ? Find(pairId, key) : Snapshot(key).Row,
            path => (rows == null ? Read([PathNames.Key(path)]).SingleOrDefault() : Snapshot(PathNames.Key(path))) is (var row, true) ? row : null, Load);
    }
    public void Dispose() => Connection.Dispose();
}
