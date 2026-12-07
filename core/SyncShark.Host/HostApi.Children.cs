using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

internal sealed partial class HostApi
{
    private async Task<ApiResult> Children(FolderChildren p, CancellationToken ct)
    {
        var pair = await Pair(p.Pair, ct);
        var path = p.Path.Length == 0 ? "" : PathNames.NormalizeCommandPath(p.Path);
        var local = p.Side == OptionKeys.LocalValue;
        if (local ? path.Length != 0 && !PathNames.IsWindowsTransferPath(path) : p.Side != SetExclusion.Remote) return new(ApiResult.Invalid);
        List<FolderChild> rows = [];
        bool listing = false;
        try {
            if (local) {
                var root = SyncRoot.Physical(pair.LocalRoot);
                var folder = SyncRoot.Physical(Path.Combine(root, path));
                if (path.Length != 0 && PathNames.RelativeUnderLocalRoot(root, folder) == null) return new(ApiResult.Refused);
                listing = true;
                foreach (var child in new DirectoryInfo(folder).EnumerateFileSystemInfos()) {
                    ct.ThrowIfCancellationRequested();
                    rows.Add(new(child.Name, child is DirectoryInfo));
                }
            } else {
                var folder = PathNames.RootedDropboxPath(pair.RemoteRoot, path);
                var pages = host.RootReader(pair).ChildrenAsync(folder, ct);
                listing = true;
                await foreach (var page in pages) {
                    listing = false;
                    foreach (var child in page.Entries) {
                        if (!PathNames.Same(PathNames.Parent(child.Path), folder) || child.Facts == null) return new(ApiResult.Partial, rows);
                        rows.Add(new(PathNames.Name(child.Path), child.Facts.IsFolder));
                    }
                    if (!page.HasMore) return new(ApiResult.Ok, rows);
                }
                return new(ApiResult.Partial, rows);
            }
        } catch (IOException e) when (listing && path.Length != 0 && rows.Count == 0 && (local ? e is DirectoryNotFoundException && Directory.Exists(SyncRoot.Physical(pair.LocalRoot)) : e is FileNotFoundException)) {
            return new(ApiResult.Ok, rows);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            return new(ApiResult.Partial, rows, RunLog.FailureTag(e));
        }
        return new(ApiResult.Ok, rows);
    }
}
