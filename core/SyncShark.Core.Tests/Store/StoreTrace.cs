using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Store;

/// <summary>The statements run on the connections a piece of work opens, and how many it opens. The store opens its own connection for each
/// write, so the public path is traced, as FolderMoveBoundaryCheck traces the loop's reads.</summary>
internal static class StoreTrace
{
    internal static async Task<(string[] Statements, int Connections)> Of(Func<Task> work)
    {
        var traced = new System.Collections.Concurrent.ConcurrentQueue<string>(); var opened = 0;
        await TraceOpened(traced.Enqueue, work, _ => Interlocked.Increment(ref opened));
        return (traced.ToArray(), opened);
    }
}
