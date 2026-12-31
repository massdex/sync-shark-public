using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Lists one folder of an account, a saved pair or a pair not created yet.</summary>
internal sealed class FolderListing(Host host, AccountBrowser browser)
{
    internal async Task<ApiResult> Children(Commands commands, FolderChildren p, Func<object?,Task> sendPage, CancellationToken ct)
    {
        // A Google Drive pair not created yet lists the selected folder by its ID and the path in it, as a pair with no records.
        if (p is { ParentId: {} selected, Account: {} account, Pair: null, Side: SetExclusion.Remote, IncludeDeleted: null }
            && Dropbox.Connections.IsGoogle(account) && !string.IsNullOrWhiteSpace(selected))
            return await ListPairChildren(p, new PairDef("", "", "", "/", PairDef.GoogleDrive, account, new([], []), null, null) { RemoteRootId = selected }, sendPage, ct);
        if (p.ParentId is {} parent) {
            if (p is not { Account: {} id, Path: "", Paged: true, Pair: null, Side: null, IncludeDeleted: null, SingleSide: false, StrictMissing: false }
                || !Dropbox.Connections.IsGoogle(id) || parent.Length != 0 && string.IsNullOrWhiteSpace(parent)) return new(ApiResult.Invalid);
#if WINDOWS
            return await commands.Google.Folders(commands, id, parent, sendPage, ct);
#else
            return new(ApiResult.Unsupported);
#endif
        }
        if (p.Account != null) {
            if (p.Pair != null || p.Side != null) return new(ApiResult.Invalid);
            return await AccountBrowser.Pages((await browser.Browser(p.Account,ct)).Children(AccountBrowser.BrowsePath(p.Path),p.IncludeDeleted == true,ct),sendPage,false,ct,missingStatus:p.StrictMissing ? ApiResult.Absent : ApiResult.Ok);
        }
        // A pair not created yet lists its chosen PC folder by absolute path: below its drive, as a pair with no records.
        if (p.Pair == null && p.Side == OptionKeys.LocalValue && p.IncludeDeleted == null && Path.IsPathFullyQualified(p.Path) && Path.GetPathRoot(p.Path) is {} drive)
            return await ListPairChildren(p with { Path = Path.GetRelativePath(drive, p.Path) is var rel && rel != "." ? rel : "" },
                new PairDef("", "", drive, "", "", "", new([], []), null, null), sendPage, ct);
        if (p.Pair == null || p.Side == null || p.IncludeDeleted != null) return new(ApiResult.Invalid);
        return await ListPairChildren(p,await host.Pair(p.Pair,ct),sendPage,ct);
    }

    // The device's rule reads the local path as given: the command rewrite could name a different folder. Null for a refused path or side.
    private string? PairPath(FolderChildren p)
    {
        var path = p.Path.Length == 0 ? "" : PathNames.NormalizeCommandPath(p.Path);
        var local = p.Side == OptionKeys.LocalValue;
        return !local && p.Side != SetExclusion.Remote ? null : local && path.Length != 0 ? host.LocalName(p.Path) : path;
    }

    private async Task<ApiResult> ListPairChildren(FolderChildren p,PairDef pair,Func<object?,Task> sendPage,CancellationToken ct)
    {
        if (PairPath(p) is not {} path) return new(ApiResult.Invalid);
        var ruled = new Dictionary<string, Exclusion>(PathNames.Comparer);
        foreach (var rule in pair.Rules.Exclusions)
            if (PathNames.Same(PathNames.Parent(rule.Path), path)) ruled.TryAdd(PathNames.Name(rule.Path), rule);
        var observed = new HashSet<string>(PathNames.Comparer);
        // What a Google Drive sign-in listed counts only while the account is still opened with that sign-in, as in the folder picker.
        object? source = null;
        bool Stale() => source != null && !host.Providers.StillBound(pair, source);
        var buffer = new FolderChildPage(p.Paged, rows => Stale() ? throw new InvalidOperationException(Text.Get(TextKey.AccountChangeStale)) : sendPage(rows));
        bool checkedOther = false;
        var result = await PairChildren.ListChildren(Root, p.Side!, path, pair, buffer, Add, ct);
        return Stale() ? new(ApiResult.Stale, Refusal: TextKey.AccountChangeStale) : result;

        async Task<IRemoteReader> Root(PairDef opened, CancellationToken token) {
            var (reader, _, account) = await host.Providers.ProviderAsync(opened, token);
            if (opened.Provider == PairDef.GoogleDrive) source = account;
            return reader;
        }

        async ValueTask Add(string name, bool folder) {
            if (!p.SingleSide && folder && ruled.ContainsKey(name) && !checkedOther) {
                checkedOther = true;
                var other = p with { Side = p.Side == OptionKeys.LocalValue ? SetExclusion.Remote : OptionKeys.LocalValue };
                // Only positive sightings mark a copy. A failed opposite listing must not hide the side the user opened.
                if (PairPath(other) is {} otherPath)
                    await PairChildren.ListChildren(host.RootReader, other.Side!, otherPath, pair, new FolderChildPage(false, sendPage), Observe, ct, retry: false);
            }
            bool both = folder && observed.Contains(name);
            bool appeared = folder && (p.SingleSide || both) && ruled.TryGetValue(name,out var rule) && rule.Kept != Kept.Both && rule.Appeared(host.Store!.Pairs.Find(pair.Id, PathNames.Key(rule.Path)));
            await buffer.Add(new(name, folder, NotSynced: both ? true : null, Appeared: appeared));
        }
        ValueTask Observe(string name, bool folder) {
            if (folder && ruled.ContainsKey(name)) observed.Add(name);
            return ValueTask.CompletedTask;
        }
    }
}
