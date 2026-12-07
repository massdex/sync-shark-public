using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

internal sealed partial class HostApi
{
    private async Task<ApiResult> Children(FolderChildren p, Func<object?,Task> sendPage, CancellationToken ct)
    {
        var pair = await Pair(p.Pair, ct);
        var path = p.Path.Length == 0 ? "" : PathNames.NormalizeCommandPath(p.Path);
        var local = p.Side == OptionKeys.LocalValue;
        if (local ? path.Length != 0 && !PathNames.IsWindowsTransferPath(path) : p.Side != SetExclusion.Remote) return new(ApiResult.Invalid);
        List<FolderChild> rows = [];
        // Output frames belong to this one listing; a failed terminal reply invalidates them all.
        int emptyBytes=ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,Array.Empty<FolderChild>())).Length-1;
        int bytes=emptyBytes; bool emitted=false;
        async ValueTask Add(FolderChild child) {
            if (p.Paged) {
                int size=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(child,ApiWire.Json).Length;
                if(rows.Count>0 && bytes+1+size>PipeFrame.MaximumPayload) {
                    await sendPage(rows.ToArray()); emitted=true; rows.Clear(); bytes=emptyBytes;
                }
                bytes+=size+(rows.Count==0?0:1);
            }
            rows.Add(child);
        }
        bool listing = false;
        try {
            if (local) {
                var root = SyncRoot.Physical(pair.LocalRoot);
                var folder = SyncRoot.Physical(Path.Combine(root, path));
                if (path.Length != 0 && PathNames.RelativeUnderLocalRoot(root, folder) == null) return new(ApiResult.Refused);
                listing = true;
                foreach (var child in new DirectoryInfo(folder).EnumerateFileSystemInfos()) {
                    ct.ThrowIfCancellationRequested();
                    await Add(new(child.Name, child is DirectoryInfo));
                }
            } else {
                var folder = PathNames.RootedDropboxPath(pair.RemoteRoot, path);
                var pages = host.RootReader(pair).ChildrenAsync(folder, ct);
                listing = true;
                await foreach (var page in pages) {
                    listing = false;
                    foreach (var child in page.Entries) {
                        if (!PathNames.Same(PathNames.Parent(child.Path), folder) || child.Facts == null) return new(ApiResult.Partial, rows);
                        await Add(new(PathNames.Name(child.Path), child.Facts.IsFolder));
                    }
                    if (!page.HasMore) return new(ApiResult.Ok, rows);
                }
                return new(ApiResult.Partial, rows);
            }
        } catch (IOException e) when (listing && !emitted && path.Length != 0 && rows.Count == 0 && (local ? e is DirectoryNotFoundException && Directory.Exists(SyncRoot.Physical(pair.LocalRoot)) : e is FileNotFoundException)) {
            return new(ApiResult.Ok, rows);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            return new(ApiResult.Partial, rows, RunLog.FailureTag(e));
        }
        return new(ApiResult.Ok, rows);
    }
}
