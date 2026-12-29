using System.Runtime.CompilerServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Host;

/// <summary>Lists a pair's notices, online-only and kept items, and applies one action to a page of notices.</summary>
internal sealed class NoticeLists(Host host, string instance)
{
    internal async Task<ApiResult> List(ItemList input,CancellationToken ct) {
        var pair = await host.Pair(input.Pair,ct);
        if (input.View == ItemList.OnlineOnly && !PairRoots.BoundIfAvailable(pair)) return new(ApiResult.NotBound);
        return await ReplyPage.Fill(Items(pair,input,ct),ct);
    }
    private async IAsyncEnumerable<(string,ItemInfo)> Items(PairDef pair,ItemList input,[EnumeratorCancellation] CancellationToken ct) {
        var store = host.Store!;
        if (input.GroupBy == null ? input.Group != null : input.GroupBy is not (ItemList.ByReason or ItemList.ByCharacter) || input.View is not (ItemList.Notices or ItemList.Ignored))
            throw new ArgumentException(nameof(input.GroupBy));
        if (input.Search != null && input.View is not (ItemList.Notices or ItemList.Ignored)) throw new ArgumentException(nameof(input.Search));
        if (input.View == ItemList.FolderKept) {
            var path = PathNames.NormalizeCommandPath(input.Path ?? throw new ArgumentException(nameof(input.Path)));
            var root = PathNames.Key(path);
            const string keptItem = "0:", keptRule = "1:"; // The page key names which of the two lists it continues.
            if (new PathScope(pair).CoversKey(Side.Local,root)) throw new KeyNotFoundException();
            if (SavedNotice.Read(store.Pairs.Find(pair.Id,root)?.LastError).Reason != nameof(TextKey.InfoFolderKept)) throw new KeyNotFoundException();
            if (input.After == null || input.After.StartsWith(keptItem,StringComparison.Ordinal))
                await foreach (var row in store.Observed.SubtreeAsync(pair.Id,root,ct,input.After?[keptItem.Length..] ?? root))
                    if (row.Local != null || row.Remote != null) yield return (keptItem+row.Key,new(row.Path));
            var rules = pair.Rules.Exclusions;
            var start = input.After?.StartsWith(keptRule,StringComparison.Ordinal) == true ? int.Parse(input.After.AsSpan(keptRule.Length),System.Globalization.CultureInfo.InvariantCulture) : 0;
            if (start < 0) throw new ArgumentOutOfRangeException(nameof(input.After));
            for (int i = start; i < rules.Count; i++) {
                var e = rules[i];
                if (PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path),root)) yield return (keptRule+(i+1).ToString(System.Globalization.CultureInfo.InvariantCulture),new(e.Path,Side:CommandText.Kept(e.Kept)));
            }
            yield break;
        }
        if (input.Path != null) throw new ArgumentException(nameof(input.Path));
        if (input.View == ItemList.OnlineOnly) {
            await foreach (var row in store.Observed.OnlineOnlyListAsync(pair.Id,ct,input.After ?? "")) if (Render.Residency(pair,row) is {} state)
                yield return (row.Key,new(state.Path,Residency:state.State.ToString(),LastObserved:state.Stale));
            yield break;
        }
        await foreach (var notice in Notices(pair,input,ct)) yield return notice;
    }
    // A whole group is previewed from one page of its rows; a page with a Next means the group does not fit one step. Null when no group is asked for.
    internal async Task<ApiResult?> GroupPage(PairDef pair,bool rowlessPreview,string? groupBy,string? group,string? search,CancellationToken ct) {
        if (groupBy == null && group == null && search == null) return null;
        if (!rowlessPreview || group == null) throw new ArgumentException(nameof(group));
        return await ReplyPage.Fill(Items(pair,new(pair.Id,ItemList.Notices,GroupBy:groupBy,Group:group,Search:search),ct).Where(row => row.Item2.Path != null),ct);
    }
    /// <summary>One view's notices matching Search: one row per group when grouped, otherwise the asked group's or the view's rows (the pair
    /// notice first, as a row without a path). By Character, the names reason is one group per refused part of its target's name, keyed by
    /// the part; a name with several parts is in each of their groups once, and items that share one name in Google Drive stay under their reason.</summary>
    private async IAsyncEnumerable<(string,ItemInfo)> Notices(PairDef pair,ItemList input,[EnumeratorCancellation] CancellationToken ct) {
        var store = host.Store!;
        const string names = nameof(TextKey.FailNameForbidden);
        var hidden = input.View switch { ItemList.Notices => false, ItemList.Ignored => true, _ => throw new ArgumentException(nameof(input.View)) };
        var byPart = input.GroupBy == ItemList.ByCharacter;
        ItemInfo Row(Notice n,bool twin) {
            if (n.Error == nameof(TextKey.MutedItem)) return new(n.Path,n.Error,Render.Reason(n,pair),Actions:[NoticeOffer.Restore]);
            var version = !hidden && RecycleRefusal.BoundHash(pair,n.Item,n.Argument) != null ? n.Argument : null;
            var actions = n.Path == null ? [] : NoticeActions.For(n.Error,hidden,version,NoticeKeys.ReplacedLocal(n.Error) && n.Argument != null,item:true,twin);
            var detail = n.Error == nameof(TextKey.DownloadIncomplete) ? n.Argument : null;
            return new(n.Path,n.Error,Render.Reason(pair,n.Error,n.Path,detail == null ? n.Argument : null,twin),n.Tries,n.NextTryMs,
                !hidden && !string.IsNullOrEmpty(n.Path) ? [..actions,NoticeOffer.Mute] : actions,version,Detail:detail,IsFolder:n.IsFolder);
        }
        // The pair's own notice belongs to no item: it counts beside the item notices of its reason. A search matches paths, so it leaves it out.
        var own = hidden || input.Search != null ? null : SavedNotice.Read(pair.LastError).Reason;
        if (input.GroupBy != null && input.Group == null) {
            // One row per group; the page key is the reason, or the part By Character.
            if (await store.Notices.NoticeCountsAsync(pair.Id,hidden,ct,input.Search) is not {} summary) yield break;
            var counts = new Dictionary<string,long>(summary,StringComparer.Ordinal);
            var refused = new HashSet<string>(StringComparer.Ordinal);
            if (byPart && counts.Remove(names))
                await foreach (var n in store.Notices.NoticesAsync(pair.Id,ct,hidden,reason:names,search:input.Search)) {
                    if (Render.SharedName(n.Error,n.Path,n.Argument)) counts[names] = counts.GetValueOrDefault(names) + 1;
                    else foreach (var part in Parts(n)) {
                        refused.Add(part);
                        counts[part] = counts.GetValueOrDefault(part) + 1;
                    }
                }
            var alone = own != null && counts.TryAdd(own,0); // No item has this reason, so the group offers no action.
            if (own != null) counts[own]++;
            foreach (var (key,count) in counts.OrderBy(x => x.Key,StringComparer.Ordinal))
                if (input.After == null || string.CompareOrdinal(key,input.After) > 0)
                    yield return (key,new(null,key,byPart && key == names ? Text.Get(TextKey.DriveNameShared) : Render.Reason(pair,refused.Contains(key) ? names : key),Actions:alone && key == own ? null : NoticeActions.For(refused.Contains(key) ? names : key,hidden,null,shared:byPart && key == names),Count:count));
            yield break;
        }
        if (own != null && input.Group == own && input.After == null)
            await foreach (var n in store.Notices.NoticesAsync(pair.Id,ct)) {
                if (n.Path == null) yield return ("",Row(n,false));
                break;
            }
        await foreach (var (n,twin) in NoticeRows(input,hidden,ct)) yield return (n.Path == null ? "" : PathNames.Key(n.Path),Row(n,twin));
    }
    private static IReadOnlySet<string> Parts(Notice n) => RenameChecks.RefusedPath(n.Error,n.Argument,n.Path!) is {} refused && WindowsNames.WindowsTarget(refused) is var (target,_)
        ? WindowsNames.WindowsParts(PathNames.Name(target)) : new HashSet<string>();
    private async IAsyncEnumerable<(Notice Row, bool Twin)> NoticeRows(ItemList input, bool hidden, [EnumeratorCancellation] CancellationToken ct, string? action = null) {
        // A character summary contains the names reason's rows whose refused target includes that part.
        var part = input.GroupBy == ItemList.ByCharacter && input.Group is {} group && WindowsNames.IsWindowsPart(group) ? group : null;
        var reason = part == null ? input.Group : nameof(TextKey.FailNameForbidden);
        // Of that reason itself it contains only the items that share one name.
        var shared = part == null && input.GroupBy == ItemList.ByCharacter && reason == nameof(TextKey.FailNameForbidden);
        if (action != null && (string.IsNullOrWhiteSpace(reason) || input.GroupBy != (part == null && !shared ? ItemList.ByReason : ItemList.ByCharacter) ||
            NoticeActions.Derived(reason) || !NoticeActions.For(reason,hidden,null,shared:shared).Contains(action))) throw new ArgumentException(nameof(input.Group));
        await foreach (var n in host.Store!.Notices.NoticesAsync(input.Pair,ct,hidden,input.After,reason,input.Search)) {
            var twin = Render.SharedName(n.Error,n.Path,n.Argument);
            if (twin ? part == null : part != null ? Parts(n).Contains(part) : !shared) yield return (n,twin);
        }
    }
    // One function: the rows that are read and committed as one page are the rows logged at the end, also when the work was cancelled or stopped before the commit.
    internal async Task<ApiResult> ApplyBatch(string method, ItemList input, bool retry, CancellationToken ct) {
        var rows = new List<Notice>();
        bool[]? committed = null;
        var hidden = input.View == ItemList.Ignored;
        var action = retry ? NoticeOffer.Retry : hidden ? NoticeOffer.Restore : NoticeOffer.Ignore;
        static string Word(bool done) => done ? NoticeActionResult.Done : NoticeActionResult.Changed;
        try { return await host.Mutate(Apply,ct); }
        finally {
            for (int i=0; i<rows.Count; i++) LogFiles.Result(action, committed != null ? Word(committed[i]) :
                ct.IsCancellationRequested ? ApiResult.Cancelled : LogLine.Stopped,rows[i].Path!,input.Pair);
        }
        async Task<ApiResult> Apply() {
            if (input.Path != null || input.View is not (ItemList.Notices or ItemList.Ignored) ||
                input.After is {} after && PathNames.Fold(PathNames.NormalizeInventoryPath(after)) != after) return new(ApiResult.Invalid);
            var pair = await host.Pair(input.Pair,ct);
            string? next = null;
            await foreach (var (row,_) in NoticeRows(input,hidden,ct,action)) {
                if (string.IsNullOrEmpty(row.Path)) continue;
                if (rows.Count == host.Settings.StoragePageSize) {
                    next = PathNames.Key(rows[^1].Path!);
                    break;
                }
                rows.Add(row);
            }
            if (next != null) {
                var counts = new Dictionary<string,long>(StringComparer.Ordinal);
                // Both the largest possible reply and the next request must fit before committing this page.
                counts[NoticeActionResult.Done] = counts[NoticeActionResult.Changed] = rows.Count;
                var reply = new ApiResult(ApiResult.Ok,new NoticeActionResult(counts,NoticeActionResult.Changed,next));
                if (ApiWire.Frame(PipeFrame.Result,reply).Length - sizeof(byte) > PipeFrame.MaximumPayload ||
                    ApiWire.CallFrame(method,input with { After = next },instance).Length - sizeof(byte) > PipeFrame.MaximumPayload) return new(ApiResult.Unrepresentable);
            }
            async Task<IReadOnlyList<(bool Found, ItemRow? Unread)>> Write() {
                var answers = await host.Store!.Pairs.ApplyNoticesAsync(pair.Id,rows,retry ? null : !hidden,input.GroupBy == ItemList.ByCharacter,ct);
                committed = [..answers.Select(answer => answer.Found)];
                return answers;
            }
            if (rows.Count == 0) committed = [];
            else if (!retry) await Write();
            else if (await host.PressRetry(pair,Write,ct) is {} refused) return refused;
            var result = NoticeActionResult.Of(committed!.Select(Word));
            return new(ApiResult.Ok,result with {Next=next});
        }
    }
}
