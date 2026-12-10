namespace SyncShark.Host;

public sealed partial class HostApi
{
    internal IAsyncEnumerable<RemotePage> AccountChildren(string account,string path,bool deleted,CancellationToken ct) =>
        Browser(account).Children(BrowsePath(path),deleted,ct);
}
