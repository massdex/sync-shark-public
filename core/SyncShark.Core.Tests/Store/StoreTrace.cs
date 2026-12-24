using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Store;

/// <summary>The statements run on the connections a piece of work opens, and how many it opens. The store opens its own connection for each
/// write, so the public path is traced, as FolderMoveBoundaryCheck traces the loop's reads.</summary>
internal static class StoreTrace
{
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> Traced = new();
    private static readonly Statement Capture = (_, sql) => Traced.Enqueue(sql);
    private static int opened;
    private static readonly OpenHook TraceOpen = (db, _, _) => { Interlocked.Increment(ref opened); sqlite3_trace(db, Capture, 0); return 0; };

    internal static async Task<(string[] Statements, int Connections)> Of(Func<Task> work)
    {
        Traced.Clear();
        opened = 0;
        Check.Require(sqlite3_auto_extension(TraceOpen) == 0, "Could not trace the store");
        try { await work(); }
        finally { sqlite3_cancel_auto_extension(TraceOpen); }
        return (Traced.ToArray(), opened);
    }
}
