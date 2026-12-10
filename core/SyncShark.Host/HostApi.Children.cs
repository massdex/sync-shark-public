using SyncShark.Core.LocalFeed;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

public sealed partial class HostApi
{
    private async Task<ApiResult> Children(FolderChildren p, Func<object?,Task> sendPage, CancellationToken ct)
    {
        if (p.Account != null) {
            if (p.Pair != null || p.Side != null) return new(ApiResult.Invalid);

            return await BrowserPages(Browser(p.Account).Children(BrowsePath(p.Path),p.IncludeDeleted == true,ct),sendPage,false,ct,missingStatus:p.StrictMissing ? ApiResult.Absent : ApiResult.Ok);
        }
        // A pair not created yet lists its chosen PC folder by absolute path: below its drive, as a pair with no records.
        if (p.Pair == null && p.Side == OptionKeys.LocalValue && p.IncludeDeleted == null && Path.IsPathFullyQualified(p.Path) && Path.GetPathRoot(p.Path) is {} drive)
            return await PairChildren(p with { Path = Path.GetRelativePath(drive, p.Path) is var rel && rel != "." ? rel : "" },
                new PairDef("", "", drive, "", "", "", new([], []), null, null), sendPage, ct);
        if (p.Pair == null || p.Side == null || p.IncludeDeleted != null) return new(ApiResult.Invalid);
        return await PairChildren(p,await Pair(p.Pair,ct),sendPage,ct);
    }

    // The device's rule reads the local path as given: the command rewrite could name a different folder. Null for a refused path or side.
    private string? PairPath(FolderChildren p)
    {
        var path = p.Path.Length == 0 ? "" : PathNames.NormalizeCommandPath(p.Path);
        var local = p.Side == OptionKeys.LocalValue;
        return !local && p.Side != SetExclusion.Remote ? null : local && path.Length != 0 ? host.LocalName(p.Path) : path;
    }

    private async Task<ApiResult> PairChildren(FolderChildren p,PairDef pair,Func<object?,Task> sendPage,CancellationToken ct)
    {
        if (PairPath(p) is not {} path) return new(ApiResult.Invalid);
        var local = p.Side == OptionKeys.LocalValue;
        var pageBuffer = new FolderChildPage(p.Paged, sendPage);
        var rules = pair.Rules.Exclusions.Select(e => PathNames.Key(e.Path)).ToHashSet(PathNames.Comparer);
        bool listing = false;
        try {
            if (local) {
                var root = SyncRoot.Physical(pair.LocalRoot);
                var folder = SyncRoot.Physical(Path.Combine(root, path));
                if (path.Length != 0 && PathNames.RelativeUnderLocalRoot(root, folder) == null) return new(ApiResult.Refused);
                listing = true;
                foreach (var child in LocalChildren.In(folder)) {
                    ct.ThrowIfCancellationRequested();
                    await pageBuffer.Add(Child(pair, rules, path, child.Name, child is DirectoryInfo));
                }
            } else {
                var folder = PathNames.RootedDropboxPath(pair.RemoteRoot, path);
                var pages = host.RootReader(pair).ChildrenAsync(folder, ct);
                listing = true;
                await foreach (var page in pages) {
                    listing = false;
                    foreach (var child in page.Entries) {
                        if (!PathNames.Same(PathNames.Parent(child.Path), folder) || child.Facts == null) return new(ApiResult.Partial, pageBuffer.Rows);
                        await pageBuffer.Add(Child(pair, rules, path, PathNames.Name(child.Path), child.Facts.IsFolder));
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
    // Broken-sync icon: a rule path whose root exists on both sides, which includes a one-side folder that something reappeared in.
    private FolderChild Child(PairDef pair, IReadOnlySet<string> rules, string path, string name, bool folder)
    {
        var key = PathNames.Key(PathNames.Child(path, name));
        return rules.Contains(key) && host.Store!.Pairs.Find(pair.Id, key) is { Local: not null, Remote: not null } ? new(name, folder, NotSynced: true) : new(name, folder);
    }
}
