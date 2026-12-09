using System.Runtime.CompilerServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Host;

public sealed partial class HostApi
{
    private static async Task<ApiResult> Page<T>(IAsyncEnumerable<(string Key,T Row)> source,CancellationToken ct) {
        var items = new List<T>(); var bytes = ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new Page<T>([],null))).Length - sizeof(byte);
        string? last = null;
        await foreach (var (key,row) in source.WithCancellation(ct)) {
            int size = JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length + (items.Any() ? ",".Length : string.Empty.Length);
            if (bytes+size+JsonSerializer.SerializeToUtf8Bytes(key).Length-"null".Length > PipeFrame.MaximumPayload)
                return last == null ? new(ApiResult.Unrepresentable) : new(ApiResult.Ok,new Page<T>(items,last));
            items.Add(row); bytes += size; last = key;
        }
        return new(ApiResult.Ok,new Page<T>(items,null));
    }
    private async Task<PairInfo> Info(PairDef pair,bool definitionOnly,CancellationToken ct) {
        var (status,log,activity)=host.LivePair(pair.Id); var phase=status?.Phase.ToString();
        if (definitionOnly) return Fit(new(pair,phase != null,phase,null,null,CurrentLog:log?.Id,Activity:activity));
        long notices = 0;
        await foreach (var _ in host.Store!.Pairs.NoticesAsync(pair.Id,ct)) notices++;
        var history = await host.History(pair.Id,ct);
        return Fit(new(pair,phase != null,phase,notices,history.Success,log?.Snapshot.Full,history.Latest,history.Complete,
            pair.LastError is {} error ? Render.Reason(pair,error) : null,log?.Id,activity));
    }
    private static PairInfo Fit(PairInfo row) {
        if(row.Activity is not {} a) return row;
        static bool Fits(PairInfo value) => ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new Page<PairInfo>([value],value.Definition.Id))).Length-sizeof(byte)<=PipeFrame.MaximumPayload;
        if(Fits(row)) return row;
        row=row with { Activity=a with {ReadPath=null,WritePath=null,RepairFolder=null,WaitReason=null} };
        return Fits(row)?row:row with {Activity=null};
    }
    private async IAsyncEnumerable<(string,PairInfo)> Pairs(PageFrom input,[EnumeratorCancellation] CancellationToken ct) {
        if (host.Store is not {} store) yield break;
        await foreach (var pair in store.Pairs.After(input.After ?? "",ct)) yield return (pair.Id,await Info(pair,input.DefinitionOnly,ct));
    }
    private async Task<ApiResult> ListItems(ItemList input,CancellationToken ct) {
        var pair = await Pair(input.Pair,ct);
        if (input.View == ItemList.OnlineOnly && !Host.BoundIfAvailable(pair)) return new(ApiResult.NotBound);
        return await Page(Items(pair,input,ct),ct);
    }
    private async IAsyncEnumerable<(string,ItemInfo)> Items(PairDef pair,ItemList input,[EnumeratorCancellation] CancellationToken ct) {
        var store = host.Store!;
        if (input.GroupBy == null ? input.Group != null || input.Search != null : input.GroupBy is not (ItemList.ByReason or ItemList.ByCharacter) || input.View is not (ItemList.Notices or ItemList.Ignored))
            throw new ArgumentException(nameof(input.GroupBy));
        if (input.View == ItemList.FolderKept) {
            var path = PathNames.NormalizeCommandPath(input.Path ?? throw new ArgumentException(nameof(input.Path)));
            var root = PathNames.Key(path);
            if (new PathScope(pair,new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType).CoversKey(Side.Local,root)) throw new KeyNotFoundException();
            if (store.Pairs.Find(pair.Id,root)?.LastError?.Split('\t')[0] != nameof(TextKey.InfoFolderKept)) throw new KeyNotFoundException();
            if (input.After == null || input.After.StartsWith("0:",StringComparison.Ordinal))
                await foreach (var row in store.Observed.SubtreeAsync(pair.Id,root,ct,input.After?["0:".Length..] ?? root))
                    if (row.Local != null || row.Remote != null) yield return ("0:"+row.Key,new(row.Path));
            var rules = pair.Rules.Exclusions;
            var start = input.After?.StartsWith("1:",StringComparison.Ordinal) == true ? int.Parse(input.After.AsSpan("1:".Length),System.Globalization.CultureInfo.InvariantCulture) : 0;
            if (start < 0) throw new ArgumentOutOfRangeException(nameof(input.After));
            for (int i = start; i < rules.Count; i++) {
                var e = rules[i];
                if (PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path),root)) yield return (FormattableString.Invariant($"1:{i+1}"),new(e.Path,Side:CommandText.Kept(e.Kept)));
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
    /// <summary>One view's notices: the pair notice and one row per group when grouped, otherwise the asked group's or the view's rows.
    /// By Character, the names reason is one group per refused part, keyed by the part, and its rows add Swap character.</summary>
    private async IAsyncEnumerable<(string,ItemInfo)> Notices(PairDef pair,ItemList input,[EnumeratorCancellation] CancellationToken ct) {
        var store = host.Store!;
        const string names = nameof(TextKey.FailNameForbidden);
        var hidden = input.View switch { ItemList.Notices => false, ItemList.Ignored => true, _ => throw new ArgumentException(nameof(input.View)) };
        var byPart = input.GroupBy == ItemList.ByCharacter;
        static string? Part(Notice n) => RenameChecks.RefusedPath(n.Error,n.Argument,n.Path!) is {} refused ? PathNames.WindowsTarget(refused)?.Part : null;
        ItemInfo Row(Notice n,bool part = false) {
            var version = !hidden && RecycleRefusal.BoundHash(pair,n.Item,n.Argument) != null ? n.Argument : null;
            return new(n.Path,n.Error,Render.Reason(n,pair),n.Tries,n.NextTryMs,n.Path == null ? [] : part ? NoticeActions.ForPart(hidden) : NoticeActions.For(n.Error,hidden,version),version);
        }
        if (input.GroupBy != null && input.Group == null) {
            // The pair notice as today's row, then one row per group; the page key is the reason, or the part By Character.
            if (!hidden && input.After == null && pair.LastError?.Split('\t',2) is [var error, ..] parts) yield return ("",Row(new(pair.Id,null,error,parts.ElementAtOrDefault(1),0,0)));
            var counts = new Dictionary<string,long>(await store.Pairs.NoticeCountsAsync(pair.Id,hidden,ct),StringComparer.Ordinal); var refused = new HashSet<string>(StringComparer.Ordinal);
            if (byPart && counts.Remove(names))
                await foreach (var n in store.Pairs.NoticesAsync(pair.Id,ct,hidden,reason:names))
                    if (Part(n) is {} part) { refused.Add(part); counts[part] = counts.GetValueOrDefault(part) + 1; }
            foreach (var (key,count) in counts.OrderBy(x => x.Key,StringComparer.Ordinal))
                if (input.After == null || string.CompareOrdinal(key,input.After) > 0)
                    yield return (key,new(null,key,Render.Reason(pair,refused.Contains(key) ? names : key),Actions:refused.Contains(key) ? NoticeActions.ForPart(hidden) : NoticeActions.For(key,hidden,null),Count:count));
            yield break;
        }
        // A part's rows are the names reason's rows that refuse that part, read in key order until a page fills.
        var ofPart = byPart && input.Group is {} group && PathNames.IsWindowsPart(group) ? group : null;
        await foreach (var n in store.Pairs.NoticesAsync(pair.Id,ct,hidden,input.After,ofPart == null ? input.Group : names,input.Search))
            if (ofPart == null || Part(n) == ofPart) yield return (n.Path == null ? "" : PathNames.Key(n.Path),Row(n,ofPart != null));
    }
}
