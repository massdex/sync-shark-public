using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.LocalFeed;

public static class LocalWalk
{
    public static IAsyncEnumerable<WalkBatch> WalkAsync(string pcRoot, RootIds expected, PathScope scope, string? underKey, CancellationToken ct) => throw new NotImplementedException();
}

public sealed record WalkBatch(IReadOnlyList<LocalSeen> Seen, IReadOnlyList<(string Key, bool IsFolder)> Unread, IReadOnlyList<(string Key, bool IsFolder)> Skipped);
