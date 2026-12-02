using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.LocalFeed;

public sealed record WalkBatch(IReadOnlyList<LocalSeen> Seen, IReadOnlyList<(string Key, bool IsFolder)> Unread, IReadOnlyList<(string Key, bool IsFolder)> Skipped);
