using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

internal sealed partial class HostApi
{
    private async Task<ApiResult> Children(FolderChildren p, Func<object?,Task> sendPage, CancellationToken ct)
    {
        if (p.Account != null) {
            if (p.Pair != null || p.Side != null) return new(ApiResult.Invalid);
            var browser = Browser(p.Account);
            return await BrowserPages(browser.Children(BrowsePath(p.Path),p.IncludeDeleted == true,ct),sendPage,false,ct,missingIsEmpty:true);
        }
        if (p.Pair == null || p.Side == null || p.IncludeDeleted != null) return new(ApiResult.Invalid);
        return await PairChildren(p,await Pair(p.Pair,ct),sendPage,ct);
    }

    private async Task<ApiResult> PairChildren(FolderChildren p,PairDef pair,Func<object?,Task> sendPage,CancellationToken ct)
    {
        var path = p.Path.Length == 0 ? "" : PathNames.NormalizeCommandPath(p.Path);
        var local = p.Side == OptionKeys.LocalValue;
        if (local ? path.Length != 0 && !PathNames.IsWindowsTransferPath(path) : p.Side != SetExclusion.Remote) return new(ApiResult.Invalid);
        var pageBuffer = new FolderChildPage(p.Paged, sendPage);
        var notSynced = pair.Rules.Exclusions.Where(e => e.Kept == Kept.Both).Select(e => PathNames.Key(e.Path)).ToHashSet(PathNames.Comparer);
        // Broken-sync icon: a Not synced folder whose root exists on both sides; one row read per Not synced child only.
        FolderChild Child(string name, bool folder) {
            var key = PathNames.Key(PathNames.Child(path, name));
            return notSynced.Contains(key) && host.Store!.Pairs.Find(pair.Id, key) is { Local: not null, Remote: not null } ? new(name, folder, NotSynced: true) : new(name, folder);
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
                    await pageBuffer.Add(Child(child.Name, child is DirectoryInfo));
                }
            } else {
                var folder = PathNames.RootedDropboxPath(pair.RemoteRoot, path);
                var pages = host.RootReader(pair).ChildrenAsync(folder, ct);
                listing = true;
                await foreach (var page in pages) {
                    listing = false;
                    foreach (var child in page.Entries) {
                        if (!PathNames.Same(PathNames.Parent(child.Path), folder) || child.Facts == null) return new(ApiResult.Partial, pageBuffer.Rows);
                        await pageBuffer.Add(Child(PathNames.Name(child.Path), child.Facts.IsFolder));
                    }
                    await pageBuffer.Flush();
                    if (!page.HasMore) return new(ApiResult.Ok, pageBuffer.Rows);
                }
                return new(ApiResult.Partial, pageBuffer.Rows);
            }
        } catch (IOException e) when (listing && !pageBuffer.Emitted && path.Length != 0 && pageBuffer.Rows.Count == 0 && (local ? e is DirectoryNotFoundException && Directory.Exists(SyncRoot.Physical(pair.LocalRoot)) : e is FileNotFoundException)) {
            return new(ApiResult.Ok, pageBuffer.Rows);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            return new(ApiResult.Partial, pageBuffer.Rows, RunLog.FailureTag(e));
        }
        return new(ApiResult.Ok, pageBuffer.Rows);
    }
}
