using SyncShark.Core.LocalFeed;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

internal static class PairChildren
{
    internal static async Task<ApiResult> ListChildren(ILocalFiles files, Func<PairDef,CancellationToken,IRemoteReader> rootReader, string side, string path, PairDef pair, FolderChildPage pageBuffer,
        Func<string, bool, ValueTask> add, CancellationToken ct, bool retry = true)
    {
        var local = side == OptionKeys.LocalValue;
        bool listing = false;
        try {
            if (local) {
                var root = SyncRoot.Physical(pair.LocalRoot);
                var selected = pair.Id.Length == 0 ? path : PathNames.Composed(path);
                var initial = selected.Length != 0 && pair.Id.Length != 0;
                while (true) {
                    var folder = SyncRoot.Physical(Path.Combine(root, selected));
                    if (selected.Length != 0 && PathNames.RelativeUnderLocalRoot(root, folder) == null) return new(ApiResult.Refused);
                    try {
                        foreach (var child in LocalChildren.In(folder)) {
                            initial = false;
                            ct.ThrowIfCancellationRequested();
                            await add(child.Name, child is DirectoryInfo);
                        }
                        return new(ApiResult.Ok, pageBuffer.Rows);
                    } catch (DirectoryNotFoundException) when (initial) {
                        initial = false;
                        var resolved = files.ResolveFolder(pair, selected);
                        if (resolved is { Facts: null }) return new(ApiResult.Ok, pageBuffer.Rows);
                        if (resolved?.Facts is not { IsFolder: true, Size: >= 0 }) return new(ApiResult.Partial, pageBuffer.Rows);
                        selected = resolved.Path;
                    }
                }
            } else {
                var folder = PathNames.RootedDropboxPath(pair.RemoteRoot, path);
                var pages = rootReader(pair,ct).ChildrenAsync(folder, ct, retry);
                listing = true;
                await foreach (var page in pages) {
                    listing = false;
                    foreach (var child in page.Entries) {
                        if (!PathNames.Same(PathNames.Parent(child.Path), folder) || child.Facts == null) return new(ApiResult.Partial, pageBuffer.Rows);
                        await add(PathNames.Name(child.Path), child.Facts.IsFolder);
                    }
                    await pageBuffer.Flush();
                    if (!page.HasMore) return new(ApiResult.Ok, pageBuffer.Rows);
                }
                return new(ApiResult.Partial, pageBuffer.Rows);
            }
        } catch (FileNotFoundException) when (listing && !pageBuffer.Emitted && path.Length != 0 && pageBuffer.Rows.Count == 0) {
            return new(ApiResult.Ok, pageBuffer.Rows);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            return new(ApiResult.Partial, pageBuffer.Rows, RunLog.FailureTag(e));
        }
    }
}
