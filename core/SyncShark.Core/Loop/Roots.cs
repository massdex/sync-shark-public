using SyncShark.Core.Contracts;
using SyncShark.Core.Store;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Loop;

public static class Roots
{
    public static Task<RootIds> ReadAsync(string pcRoot, string remoteRoot, IRemoteReader reader, CancellationToken ct) => throw new NotImplementedException();
}
