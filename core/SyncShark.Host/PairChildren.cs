using SyncShark.Core.LocalFeed;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

internal static class PairChildren
{
    internal static async Task<ApiResult> ListChildren(Func<PairDef,CancellationToken,Task<IRemoteReader>> rootReader, string side, string path, PairDef pair, FolderChildPage pageBuffer,
        Func<string, bool, ValueTask> add, CancellationToken ct, bool retry = true, ILocalFiles? files = null, bool shared = false)
    {
        bool listing = false;
        try {
            if (side == OptionKeys.LocalValue) return await ListLocal(path, pair, pageBuffer, add, ct, files);
            if (RelativePaths.IsRespelled(path)) return new(ApiResult.Invalid);
            var folder = PathNames.RootedDropboxPath(pair.RemoteRoot, path);
            var pages = (await rootReader(pair,ct)).ChildrenAsync(folder, ct, retry);
            listing = true;
            await foreach (var page in pages) {
                listing = false;
                foreach (var child in page.Entries) {
                    if (!PathNames.Same(PathNames.Parent(child.Path), folder) || child.Facts == null) return new(ApiResult.Partial, pageBuffer.Rows);
                    var name = PathNames.Name(child.Path);
                    // Several Drive items of one name have no path of their own to choose. The name they share is given only on request, and never the spelling the store keeps them under.
                    if (pair.Provider == PairDef.GoogleDrive && (RelativePaths.IsRespelled(name) || !shared && RelativePaths.IsRespelled(child.Facts.Id))) continue;
                    await add(name, child.Facts.IsFolder);
                }
                await pageBuffer.Flush();
                if (!page.HasMore) return new(ApiResult.Ok, pageBuffer.Rows);
            }
            return new(ApiResult.Partial, pageBuffer.Rows);
        } catch (FileNotFoundException) when (listing && !pageBuffer.Emitted && path.Length != 0 && pageBuffer.Rows.Count == 0) {
            return new(ApiResult.Ok, pageBuffer.Rows);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            return new(ApiResult.Partial, pageBuffer.Rows, RunLog.FailureTag(e));
        }
    }

    private static async Task<ApiResult> ListLocal(string path, PairDef pair, FolderChildPage pageBuffer,
        Func<string, bool, ValueTask> add, CancellationToken ct, ILocalFiles? files)
    {
        var root = SyncRoot.Physical(pair.LocalRoot);
        var initial = path.Length != 0;
        while (true) {
            var folder = SyncRoot.Physical(Path.Combine(root, path));
            if (path.Length != 0 && PathNames.RelativeUnderLocalRoot(root, folder) == null) return new(ApiResult.Refused);
            try {
                foreach (var child in LocalChildren.In(folder)) {
                    initial = false;
                    ct.ThrowIfCancellationRequested();
                    await add(child.Name, child is DirectoryInfo);
                }
                return new(ApiResult.Ok, pageBuffer.Rows);
            } catch (DirectoryNotFoundException) when (initial) {
                if (files == null && !Directory.Exists(root)) throw;
                var resolved = files?.ResolveFolder(pair, path);
                if (files == null || resolved is { Facts: null }) return new(ApiResult.Ok, pageBuffer.Rows);
                if (resolved?.Facts is not { IsFolder: true, Size: >= 0 }) return new(ApiResult.Partial, pageBuffer.Rows);
                initial = false;
                path = resolved.Path;
            }
        }
    }
}
