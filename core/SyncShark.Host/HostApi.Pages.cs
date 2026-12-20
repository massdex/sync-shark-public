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
    private async Task<PairInfo> Info(PairDef pair,bool definitionOnly,CancellationToken ct) =>
        await TryInfo(pair,definitionOnly,ct) ?? throw new KeyNotFoundException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,pair.Id)));
    private async Task<PairInfo?> TryInfo(PairDef pair,bool definitionOnly,CancellationToken ct) {
        var (status,log,activity)=host.LivePair(pair.Id); var phase=status?.Phase.ToString(); var attached=status?.ObservationAttached ?? false;
        var canCancel = status?.CanCancelRepair == true;
        if (definitionOnly) return Fit(new(pair,phase != null,phase,null,null,CurrentLog:log?.Id,Activity:activity,HoldReason:host.HoldReason,ObservationAttached:attached,CanCancelRepair:canCancel));
        // The store groups item and derived notices; a pair-level error has no item key.
        if (await host.Store!.Pairs.NoticeCountsAsync(pair.Id,false,ct) is not {} counts) return null;
        var notices = counts.Values.Sum() + (pair.LastError == null ? 0 : 1);
        var history = await host.RunReader.History(pair.Id,ct);
        return Fit(new(pair,phase != null,phase,notices,history.Success,log?.Snapshot.Full,history.Latest,history.Complete,
            pair.LastError is {} error ? Render.Reason(pair,error) : null,log?.Id,activity,host.HoldReason,attached,canCancel));
    }
    private static PairInfo Fit(PairInfo row) {
        if(row.Activity is not {} a) return row;
        static bool Fits(PairInfo value) => ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new Page<PairInfo>([value],value.Definition.Id))).Length-sizeof(byte)<=PipeFrame.MaximumPayload;
        if(Fits(row)) return row;
        row=row with { Activity=a with {ReadPath=null,WritePath=null,RepairFolder=null,WaitReason=null} };
        return Fits(row)?row:row with {Activity=null};
    }
    internal async IAsyncEnumerable<(string,PairInfo)> Pairs(PageFrom input,[EnumeratorCancellation] CancellationToken ct) {
        if (host.Store is not {} store) yield break;
        await foreach (var pair in store.Pairs.After(input.After ?? "",ct))
            if (await TryInfo(pair,input.DefinitionOnly,ct) is {} row) yield return (pair.Id,row);
    }
    private async Task<ApiResult> ReadActivity(ActivityRequest request, Func<object?,Task> progress, CancellationToken ct) {
        if(request.Action==ActivityRead.Progress) return Presentation.ActivityReader.ReadProgress(request,
            host.WorkingFiles(request),host.Settings.StoragePageSize,DeviceWords.Device,DeviceWords.Bin,ct);
        async Task<List<PairInfo>> Selected() {
            var result = new List<PairInfo>();
            if (host.Store is not {} store) return result;
            void Add(PairDef pair) {
                if (!Presentation.ActivityReader.Selected(request,pair)) return;
                result.Add(new(pair,false,null,null,null,CurrentLog:host.CurrentLog(pair.Id)?.Id));
            }
            if (request.Pair is {} id) {
                if (store.Pairs.Find(id) is {} pair) Add(pair);
            } else await foreach (var pair in store.Pairs.After(string.Empty,ct)) Add(pair);
            return result;
        }
        var pairs = await Selected();
        var index=request.Query is {Span:null,SpanEnd:null} && request.DetailLog==null ? host.Index : null;
        var names=pairs.ToDictionary(p=>p.Definition.Id,p=>p.Definition.Name);
        var search=Presentation.ActivityReader.Matches(request.Query?.Search ?? string.Empty,DeviceWords.Device,DeviceWords.Bin,out var field,out var label);
        var window=index==null ? null : new ActivityBlockWindow(host.Settings);
        Task<ApiResult> Read(RunLines input,CancellationToken token,Func<DateTime,Task>? previous) => index==null
            ? host.RunReader.Lines(input,token,previous)
            : host.RunReader.Read(input,token,previous,index,request,names[input.Pair],field,label,window);
        var result = await Presentation.ActivityReader.ReadPage(request,pairs,host.RunReader.Runs,Read,
            host.Settings.StoragePageSize,DeviceWords.Device,DeviceWords.Bin,progress,ct,search);
        var current = await Selected();
        if (!pairs.Select(p => p.Definition.Id).SequenceEqual(current.Select(p => p.Definition.Id))) return new(ApiResult.Stale);
        if (result.Value is ActivityPage page && !pairs.Select(p => p.Definition.Name).SequenceEqual(current.Select(p => p.Definition.Name))) {
            names = current.ToDictionary(p => p.Definition.Id,p => p.Definition.Name);
            var rows = page.Rows.Select(row => row with { PairName = names[row.Line.Pair!] }).ToArray();
            result = result with { Value = page with { Rows = rows } };
        }
        return result;
    }
    private async Task<ApiResult> ListItems(ItemList input,CancellationToken ct) {
        var pair = await Pair(input.Pair,ct);
        if (input.View == ItemList.OnlineOnly && !Host.BoundIfAvailable(pair)) return new(ApiResult.NotBound);
        return await Page(Items(pair,input,ct),ct);
    }
    private async IAsyncEnumerable<(string,ItemInfo)> Items(PairDef pair,ItemList input,[EnumeratorCancellation] CancellationToken ct) {
        var store = host.Store!;
        if (input.GroupBy == null ? input.Group != null : input.GroupBy is not (ItemList.ByReason or ItemList.ByCharacter) || input.View is not (ItemList.Notices or ItemList.Ignored))
            throw new ArgumentException(nameof(input.GroupBy));
        if (input.Search != null && input.View is not (ItemList.Notices or ItemList.Ignored)) throw new ArgumentException(nameof(input.Search));
        if (input.View == ItemList.FolderKept) {
            var path = PathNames.NormalizeCommandPath(input.Path ?? throw new ArgumentException(nameof(input.Path)));
            var root = PathNames.Key(path);
            if (new PathScope(pair).CoversKey(Side.Local,root)) throw new KeyNotFoundException();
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
    /// <summary>One view's notices matching Search: one row per group when grouped, otherwise the asked group's or the view's rows (the pair
    /// notice first, as a row without a path). By Character, the names reason is one group per refused part of its target's name, keyed by
    /// the part; a name with several parts is in each of their groups once.</summary>
    private async IAsyncEnumerable<(string,ItemInfo)> Notices(PairDef pair,ItemList input,[EnumeratorCancellation] CancellationToken ct) {
        var store = host.Store!;
        const string names = nameof(TextKey.FailNameForbidden);
        var hidden = input.View switch { ItemList.Notices => false, ItemList.Ignored => true, _ => throw new ArgumentException(nameof(input.View)) };
        var byPart = input.GroupBy == ItemList.ByCharacter;
        ItemInfo Row(Notice n) {
            if (n.Error == nameof(TextKey.MutedItem)) return new(n.Path,n.Error,Render.Reason(n,pair),Actions:[NoticeOffer.Restore]);
            var version = !hidden && RecycleRefusal.BoundHash(pair,n.Item,n.Argument) != null ? n.Argument : null;
            var actions = n.Path == null ? [] : NoticeActions.For(n.Error,hidden,version);
            var detail = n.Error == nameof(TextKey.DownloadIncomplete) ? n.Argument : null;
            return new(n.Path,n.Error,Render.Reason(pair,n.Error,n.Path,detail == null ? n.Argument : null),n.Tries,n.NextTryMs,
                !hidden && !string.IsNullOrEmpty(n.Path) ? [..actions,NoticeOffer.Mute] : actions,version,Detail:detail,IsFolder:n.IsFolder);
        }
        if (input.GroupBy != null && input.Group == null) {
            // One row per group; the page key is the reason, or the part By Character.
            if (await store.Pairs.NoticeCountsAsync(pair.Id,hidden,ct,input.Search) is not {} summary) yield break;
            var counts = new Dictionary<string,long>(summary,StringComparer.Ordinal); var refused = new HashSet<string>(StringComparer.Ordinal);
            if (byPart && counts.Remove(names))
                await foreach (var n in store.Pairs.NoticesAsync(pair.Id,ct,hidden,reason:names,search:input.Search))
                    foreach (var part in Parts(n)) { refused.Add(part); counts[part] = counts.GetValueOrDefault(part) + 1; }
            foreach (var (key,count) in counts.OrderBy(x => x.Key,StringComparer.Ordinal))
                if (input.After == null || string.CompareOrdinal(key,input.After) > 0)
                    yield return (key,new(null,key,Render.Reason(pair,refused.Contains(key) ? names : key),Actions:NoticeActions.For(refused.Contains(key) ? names : key,hidden,null),Count:count));
            yield break;
        }
        await foreach (var n in NoticeRows(input,hidden,ct)) yield return (n.Path == null ? "" : PathNames.Key(n.Path),Row(n));
    }
    private static IReadOnlySet<string> Parts(Notice n) => RenameChecks.RefusedPath(n.Error,n.Argument,n.Path!) is {} refused && PathNames.WindowsTarget(refused) is var (target,_)
        ? PathNames.WindowsParts(PathNames.Name(target)) : new HashSet<string>();
    private async IAsyncEnumerable<Notice> NoticeRows(ItemList input, bool hidden, [EnumeratorCancellation] CancellationToken ct, string? action = null) {
        // A character summary contains the names reason's rows whose refused target includes that part.
        var part = input.GroupBy == ItemList.ByCharacter && input.Group is {} group && PathNames.IsWindowsPart(group) ? group : null;
        var reason = part == null ? input.Group : nameof(TextKey.FailNameForbidden);
        if (action != null && (string.IsNullOrWhiteSpace(reason) || input.GroupBy != (part == null ? ItemList.ByReason : ItemList.ByCharacter) ||
            NoticeActions.Derived(reason) || !NoticeActions.For(reason,hidden,null).Contains(action))) throw new ArgumentException(nameof(input.Group));
        await foreach (var n in host.Store!.Pairs.NoticesAsync(input.Pair,ct,hidden,input.After,reason,input.Search))
            if (part == null || Parts(n).Contains(part)) yield return n;
    }
    private async Task<ApiResult> ApplyNoticeBatch(string method, ItemList input, bool retry, CancellationToken ct) {
        var rows = new List<Notice>(); bool[]? committed = null;
        var hidden = input.View == ItemList.Ignored;
        var action = retry ? NoticeOffer.Retry : hidden ? NoticeOffer.Restore : NoticeOffer.Ignore;
        static string Word(bool done) => done ? NoticeActionResult.Done : NoticeActionResult.Changed;
        try { return await Mutate(Apply,ct); }
        finally {
            for (int i=0; i<rows.Count; i++) LogFiles.Result(action, committed != null ? Word(committed[i]) :
                ct.IsCancellationRequested ? ApiResult.Cancelled : LogLine.Stopped,rows[i].Path!,input.Pair);
        }
        async Task<ApiResult> Apply() {
            if (input.Path != null || input.View is not (ItemList.Notices or ItemList.Ignored) ||
                input.After is {} after && PathNames.Fold(PathNames.NormalizeInventoryPath(after)) != after) return new(ApiResult.Invalid);
            var pair = await Pair(input.Pair,ct);
            string? next = null;
            await foreach (var row in NoticeRows(input,hidden,ct,action)) {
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
            committed = rows.Count == 0 ? [] : await host.Store!.Pairs.ApplyNoticesAsync(pair.Id,rows,retry ? null : !hidden,input.GroupBy == ItemList.ByCharacter,ct);
            var result = NoticeActionResult.Of(committed.Select(Word));
            if (retry && result.Counts.ContainsKey(NoticeActionResult.Done)) host.SignalRetry(pair.Id);
            return new(ApiResult.Ok,result with {Next=next});
        }
    }
}
