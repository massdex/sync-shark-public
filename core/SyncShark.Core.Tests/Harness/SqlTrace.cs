using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace SyncShark.Core.Tests.Harness;

/// <summary>Counts statements and changed rows on the actual connections used by a settled phase.</summary>
internal sealed class SqlTrace
{
    private readonly Dictionary<SqliteConnection, int> _live = new();
    private readonly SQLitePCL.strdelegate_trace _trace;
    private int _closedRows;
    private int _statements;
    private bool _detached;

    // Native hooks reach the private connections SQLite opens inside the store, which no managed handle above exposes.
    internal delegate int OpenHook(nint db, nint error, nint api);
    private delegate void Statement(nint context, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql);
    [DllImport("e_sqlite3")] internal static extern int sqlite3_auto_extension(OpenHook hook);
    [DllImport("e_sqlite3")] internal static extern int sqlite3_cancel_auto_extension(OpenHook hook);
    [DllImport("e_sqlite3")] private static extern nint sqlite3_trace(nint db, Statement trace, nint context);

    /// <summary>Hands on every statement of each connection that opens while the work runs, after showing that connection to <paramref name="opened"/>.</summary>
    internal static async Task TraceOpened(Action<string> heard, Func<Task> work, Action<nint>? opened = null)
    {
        Statement statement = (_, sql) => heard(sql);
        OpenHook open = (db, _, _) => { opened?.Invoke(db); sqlite3_trace(db, statement, 0); return 0; };
        // A connection can outlive the work, and SQLite does not keep its callbacks from being collected: they stay until the process ends.
        GCHandle.Alloc(open);
        Check.Require(sqlite3_auto_extension(open) == 0, "Could not trace the opened connections");
        try { await work(); }
        finally { sqlite3_cancel_auto_extension(open); }
    }

    /// <summary>The steps by which SQLite would run a command.</summary>
    internal static List<string> Plan(SqliteCommand command)
    {
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        using var reader = command.ExecuteReader();
        var steps = new List<string>();
        while (reader.Read()) steps.Add(reader.GetString(3));
        return steps;
    }

    private SqlTrace() => _trace = (_, text) =>
    {
        if (!string.IsNullOrEmpty(text)) Interlocked.Increment(ref _statements);
    };

    internal static SqlTrace Attach(params SqliteConnection[] connections)
    {
        var trace = new SqlTrace();
        try { foreach (var db in connections) trace.Observe(db, true); }
        catch { trace.Detach(); throw; }
        return trace;
    }

    internal void Observe(SqliteConnection db, bool opening)
    {
        lock (_live)
        {
            if (_detached) return;
            if (opening)
            {
                _live.Add(db, SQLitePCL.raw.sqlite3_total_changes(db.Handle!));
                try { SQLitePCL.raw.sqlite3_trace(db.Handle!, _trace, null); }
                catch { _live.Remove(db); throw; }
            }
            else if (_live.Remove(db, out var baseline))
            {
                _closedRows += SQLitePCL.raw.sqlite3_total_changes(db.Handle!) - baseline;
                SQLitePCL.raw.sqlite3_trace(db.Handle!, (SQLitePCL.strdelegate_trace)null!, null);
            }
        }
    }

    internal int Statements => Volatile.Read(ref _statements);

    /// <summary>Sample after the phase's writers settle; the native counters issue no SQL.</summary>
    internal int TotalChanges
    {
        get { lock (_live) return _closedRows + _live.Sum(o => SQLitePCL.raw.sqlite3_total_changes(o.Key.Handle!) - o.Value); }
    }

    internal void Detach()
    {
        lock (_live)
        {
            foreach (var db in _live.Keys.ToArray()) Observe(db, false);
            _detached = true;
        }
    }
}
