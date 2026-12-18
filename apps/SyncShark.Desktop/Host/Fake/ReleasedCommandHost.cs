using EngineText = SyncShark.Core.Contracts.Text;
using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host.Contracts;
using PairPhase = SyncShark.Core.Contracts.PairPhase;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Release command boundary; all effects occur in fixture memory.</summary>
public sealed partial class ReleasedCommandHost : IStructuredHost
{
    private readonly Dictionary<string, PairInfo> pairs;
    private readonly Dictionary<string,AccountInfo> accounts;
    private readonly FakeHostState state;
    /// <summary>Signals that a released command changed state displayed by the workspace.</summary>
    public event Action? Changed;
    /// <summary>Whether commands can be sent to the simulated host.</summary>
    public bool Present
    {
        get => state.Reachability != HostReachability.NotRunning;
        set => state.Reachability = value ? HostReachability.Ok : HostReachability.NotRunning;
    }
    /// <summary>Simulates losing the next dispatched reply after the command takes effect.</summary>
    public bool LoseNextReply { get; set; }
    /// <summary>Holds dispatched replies until this task completes, as a slow host would.</summary>
    public Task? HoldReplies { get; set; }
    /// <summary>A startup refusal returned by the fixture instead of healthy status.</summary>
    public string? StartupRefusal
    {
        get => state.StartupRefused ? state.StartupNotice : null;
        set { state.StartupNotice = value; state.StartupRefused = value != null; }
    }
    /// <summary>Counts dispatched commands, excluding validation and pre-send failures.</summary>
    public string? UnavailableReason => Present?StartupRefusal:FakeHostText.HostCannotServe;
    internal Pin? LastPin { get; private set; }
    public int Sends { get; private set; }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<PairInfo> Pairs { get { lock (state.Gate) return pairs.Values.Select(PairFacts).ToArray(); } }
    private PairInfo PairFacts(PairInfo pair)
    {
        var count = Items(pair.Definition.Id).Count(n => !n.Hidden && !muted.Contains((pair.Definition.Id,n.Item.Path)));
        pair = pair with { Notices = count, ObservationAttached = pair.Running };
        var members=state.Runs.Values.Where(x=>x.PairId==pair.Definition.Id).ToArray();
        if (members.Length == 0) return pair; // A pair seeded without fixture runs keeps the run facts it was given.
        var runs=members.Where(x=>!x.IsAutoSync);
        RepairSpan? Span(FakeRunState? run)=>run==null?null:new(run.RunId,0,run.IsLive?null:run.Position,run.EndedAt,run.IsLive?null:run.Completed,run.StartedAt);
        var ended = runs.Where(x => x.EndedAt.HasValue);
        return pair with { CurrentLog=members.Where(x=>x.IsLive).MinBy(x=>x.StartedAt)?.RunId, Phase=members.Any(x=>x.IsLive)?nameof(PairPhase.Acting):nameof(PairPhase.Idle), RunningFull=Span(runs.FirstOrDefault(x=>x.IsLive)), LastEndedFull=Span(ended.MaxBy(x=>x.EndedAt)),LastSuccessfulFullEnd=ended.Where(x=>x.Completed).Max(x=>x.EndedAt),HistoryReadable=true };
    }
    private readonly HashSet<(string Pair,string? Path)> muted = [];
    private readonly Dictionary<string,List<(ItemInfo Item,bool Hidden)>> items=new();
    internal List<(ItemInfo Item,bool Hidden)> Items(string id)=>items[id];
    public static ReleasedCommandHost Sample() => Sample(new FakeHostState());
    internal static ReleasedCommandHost Sample(FakeHostState state) {
        var sample=FakeHostSamples.Create();
        foreach(var run in sample.Runs) state.Runs[run.RunId]=run;
        var host=new ReleasedCommandHost([],state);
        foreach(var (pair,account,notices) in sample.Pairs) { host.Put(pair,account); host.Items(pair.Definition.Id).AddRange(notices.Select(n=>(n,false))); }
        return host;
    }
    public ReleasedCommandHost(IEnumerable<PairInfo> seed):this(seed,new FakeHostState()) {}
    private ReleasedCommandHost(IEnumerable<PairInfo> seed,FakeHostState state) { this.state=state; pairs=state.Pairs; accounts=new(); foreach(var p in seed) Put(p); }
    private void Put(PairInfo p,string? displayName=null) {pairs[p.Definition.Id]=p; accounts.TryAdd(p.Definition.ConnectionId,new(p.Definition.ConnectionId,displayName,Provider:p.Definition.Provider));items.TryAdd(p.Definition.Id,[]);}
    // The engine catalog's own read/act kind decides which successful replies make watchers reload.
    private static readonly HashSet<string> ChangingMethods = ChangingCatalog();
    private static HashSet<string> ChangingCatalog() {
        using var doc=CliCatalogResource.Load(typeof(ResourceNames).Assembly,ResourceNames.Cli);
        return CliCatalogResource.ChangingMethods(doc.RootElement);
    }
    private Task<ApiResult> ReadActivity(ActivityRequest request, Func<object?,Task> progress, CancellationToken ct)
    {
        var selected = Pairs.Where(p => (request.Pair == null || p.Definition.Id == request.Pair) &&
            (string.IsNullOrEmpty(request.Account) || p.Definition.ConnectionId == request.Account)).ToArray();
        return new FakeRunService(state, new()).ReadActivity(request, selected, progress, ct);
    }

    public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
        ct.ThrowIfCancellationRequested();
        var refused = state.NotServing();
        if (refused?.Status == ApiResult.NotRunning) return refused;
        Sends++;
        if (refused != null) return refused;
        ApiResult reply;
        try {
            if (method == HostMethods.For<ActivityRequest>() && input is ActivityRequest request)
                reply = await ReadActivity(request, _ => Task.CompletedTask, ct);
            else if (method == HostMethods.For<ActivityRequest>() && input is ValueTuple<ActivityRequest,Func<object?,Task>> stream)
                reply = await ReadActivity(stream.Item1, stream.Item2, ct);
            else lock (state.Gate) reply = Apply(method, input);
        } catch (Exception e) when (e is InvalidDataException or ArgumentException or KeyNotFoundException) {
            reply = new(ApiResult.Faults.Invalid, Reason: e.Message);
        }
        if (LoseNextReply) { LoseNextReply = false; return new(ApiResult.Unknown); }
        if(reply.IsOk() && ChangingMethods.Contains(method) && input is not (EmptyBin { Preview:true } or RepairPair or SetExclusion { Preview:true } or AcceptRoots { Preview:true } or AddPair { Preview:true })) Changed?.Invoke();
        if (HoldReplies is { } hold) await hold.WaitAsync(ct).ConfigureAwait(false);
        return reply;
    }
    // One case per host method, as the host registers them; batch notice actions are told apart from plain notice reads by method.
    private ApiResult Apply<T>(string method,T input) {
        switch(input) {
        case FolderChildren folder when method == HostMethods.For<FolderChildren>():
            return ListFolders(folder);
        case PairUpdate update: return UpdatePair(update);
        case PairId cancel when method == HostMethods.PairCancelRepair:
            if (!pairs.TryGetValue(cancel.Id,out var target)) return new(ApiResult.Absent);
            return new(TryCancelRepair(target) ? ApiResult.Ok : ApiResult.Stale);
        case RepairPair r: var p=pairs[r.Id]; return !p.Running||p.Definition.LastError!=null ? new(ApiResult.Failed,Reason:p.Definition.LastError??FakeHostText.RepairBlocked):new(ApiResult.Ok,FakeHostSamples.RepairEnd);
        case SetPaused s: SetPausedState(s); break;
        case AccountId a: accounts.Remove(a.Id); return new(ApiResult.Ok,a);
        case AccountList query when method==HostMethods.For<AccountList>(): return new(ApiResult.Ok,accounts.Values.Where(a => query.Id == null || a.Id == query.Id).ToArray());
        case Empty when method==HostMethods.For<AccountList>(): return new(ApiResult.Ok,accounts.Values.ToArray());
        case Empty when method==HostMethods.DriveList: return new(ApiResult.Ok,accounts.Values.Select(a=>new DriveStateRow(a.Id,null,false,null,null)).ToArray());
        case Empty when method==HostMethods.AccountConnect: var id=Guid.NewGuid().ToString("N"); accounts.Add(id,new(id,Provider:global::SyncShark.Dropbox.DropboxProtocol.ProviderId)); return new(ApiResult.Ok,new AccountId(id));
        case SetExclusion b: return FolderBatch(b);
        case AddPair a:
            if(!accounts.ContainsKey(a.Account)) return new(ApiResult.Refused,Reason:FakeHostText.AccountNotConnected);
            if (a.Ignores?.Any(i => i?.Value == null) == true) return new(ApiResult.Invalid,Refusal:TextKey.InvalidIgnoreValue);
            if (IgnoreRule.Edit([],null,a.Ignores ?? [],out var ignores) is {} invalid) return new(ApiResult.Refused,Refusal:invalid);
            var def=new PairDef(Guid.NewGuid().ToString("N"),a.Name,a.Local,a.Remote,global::SyncShark.Dropbox.DropboxProtocol.ProviderId,a.Account,new([],ignores,FirstSyncs:[new("",a.FirstSync switch {"pc"=>global::SyncShark.Core.Contracts.FirstRunPolicy.LocalWins,"dropbox"=>global::SyncShark.Core.Contracts.FirstRunPolicy.DropboxWins,_=>global::SyncShark.Core.Contracts.FirstRunPolicy.NewestWins},a.OneSide switch {FolderStateChange.Match=>OneSidePolicy.MatchExactly,FolderStateChange.Keep=>OneSidePolicy.KeepEverything,_=>OneSidePolicy.RespectDeletes})]),null,null); var addScope=Scope(def.Rules,a.Rows); if(a.Preview) return new(ApiResult.Ok,addScope); def=def with {Rules=addScope.Rules}; Put(new(def,true,null,0,null,HistoryReadable:true));return new(ApiResult.Ok,def);
        case RemovePair r: pairs.Remove(r.Id); items.Remove(r.Id); muted.RemoveWhere(m=>m.Pair==r.Id); break;
        case AcceptRoots r when !r.ValidChoice(): return new(ApiResult.Invalid);
        case AcceptRoots { Account: not null } r: var root=pairs[r.Id]; var moveScope=Scope(root.Definition.Rules,r.Rows); if(r.Preview) return new(ApiResult.Ok,moveScope); Put(root with {Definition=root.Definition with {Rules=moveScope.Rules,LocalRoot=r.Local??root.Definition.LocalRoot,ConnectionId=r.Account,RemoteRoot=r.Remote!}}); return new(ApiResult.Ok,pairs[r.Id].Definition);
        case AcceptRoots r: _=pairs[r.Id]; break;
        case Pin pin when method == HostMethods.ItemPin: _ = pairs[pin.Pair]; LastPin = pin; break;
        case ItemList q when method == HostMethods.For<ItemList>(): return Notices(q);
        case ItemList { Group: not null } q when method == HostMethods.ItemRetry || method == HostMethods.ItemSetIgnored:
            return ApplyGroup(method, q);
        case DeleteRefusedVersion d: if(Items(d.Pair).RemoveAll(n=>!n.Hidden&&n.Item.Path==d.Path&&n.Item.Version==d.Version)!=1)return new(ApiResult.Stale);break;
        case SetIgnored s when s.Mute || !s.Ignored && s.Notice == EngineText.MutedItemCode:
            return ApplyMute(s) ? new(ApiResult.Ok) : new(ApiResult.Absent);
        case SetIgnored s:var notices=Items(s.Pair);var i=notices.FindIndex(n=>n.Item.Path==s.Path&&n.Hidden!=s.Ignored);if(i<0)return new(ApiResult.Absent);SetVisibility(notices,i,s.Ignored);break;
        case EmptyBin bin: return new(ApiResult.Ok, bin.Preview ? 0L : null);
        case HostSettings: break;
        case ItemPath v: if(!Items(v.Pair).Any(n=>n.Item.Path==v.Path&&!n.Hidden))return new(ApiResult.Absent);break;
        default: return new(ApiResult.Unsupported);
        }
        return new(ApiResult.Ok);
    }

    // Only the state change lives here; the reply words stay with the dispatch that owns them.
    private bool TryCancelRepair(PairInfo target) {
        if (!target.CanCancelRepair) return false;
        Put(target with {CanCancelRepair=false, Phase=PairPhase.Observing.ToString(), Activity=null});
        return true;
    }

    private void SetPausedState(SetPaused change) {
        foreach (var entry in change.Id == null ? pairs.Values.ToArray() : new[] { pairs[change.Id] }) {
            var definition = entry.Definition with { Rules = entry.Definition.Rules with { Paused = change.Paused } };
            Put(entry with { Definition=definition, Running=!change.Paused });
        }
    }

    private bool ApplyMute(SetIgnored s) {
        if (!s.Mute) return muted.Remove((s.Pair,s.Path));
        if (string.IsNullOrEmpty(s.Path) || !Items(s.Pair).Any(n=>n.Item.Path==s.Path)) return false;
        muted.Add((s.Pair,s.Path));
        return true;
    }

    private ApiResult ListFolders(FolderChildren folder)
    {
        // A pair not created yet lists its chosen PC folder by absolute path.
        if(folder.Pair==null)return folder.Side=="local" && Path.IsPathFullyQualified(folder.Path) ? ApiResult.Success with { Value = SampleChildren("") } : new(ApiResult.Invalid);
        var config=pairs[folder.Pair].Definition;
        if (folder.Side is not ("local" or SetExclusion.Remote)) return new(ApiResult.Invalid);
        var contents=SampleChildren(folder.Path).Select(child=>{
            var path=PathNames.Child(folder.Path,child.Name); var rule=config.Rules.Exclusions.FirstOrDefault(r=>PathNames.Same(r.Path,path));
            var appeared=rule is {Kept:not Kept.Both} && Items(config.Id).Any(n=>n.Item.Path==path && n.Item.Appeared());
            var both=rule?.Kept==Kept.Both || appeared;
            return rule!=null && !both && (rule.Kept==Kept.Local)!=(folder.Side=="local") ? null : child with {NotSynced=both,Appeared=appeared};
        }).OfType<FolderChild>().ToArray(); return ApiResult.Success with { Value = contents };
    }

    private ApiResult UpdatePair(PairUpdate update)
    {
        if (!update.ValidChange()) return new(ApiResult.Invalid);
        if (update.Ignores != null || update.IgnoreRuleDelta != null) {
            var current = pairs[update.Id];
            var rules = current.Definition.Rules;
            if (IgnoreRule.Edit(rules.Ignores, update.OriginalIgnores, update.Ignores ?? [update.IgnoreRuleDelta!.Rule],
                out var next, update.IgnoreRuleDelta?.Added) is {} error) return new(ApiResult.Refused, Refusal: error);
            if (!ReferenceEquals(next, rules.Ignores))
                Put(current with { Definition = current.Definition with { Rules = rules with { Ignores = next } } });
        } else {
            if (update.Name is {} name && string.IsNullOrWhiteSpace(name)) return new(ApiResult.Invalid);
            var old = pairs[update.Id];
            var definition = old.Definition;
            var rules = definition.Rules with {
                NewFilesOnlineOnly = update.NewFilesOnlineOnly ?? definition.Rules.NewFilesOnlineOnly,
                DropboxIcon = update.DropboxIcon ?? definition.Rules.DropboxIcon,
                FixWindowsNames = update.FixWindowsNames switch {
                    null => definition.Rules.FixWindowsNames, PairUpdate.On => true, PairUpdate.Off => false, _ => null
                }
            };
            pairs[update.Id] = old with { Definition = definition with { Name = update.Name ?? definition.Name, Rules = rules } };
        }
        return new(ApiResult.Ok, pairs[update.Id].Definition);
    }

    private ApiResult ApplyGroup(string method, ItemList q)
    {
        var hidden = q.View == ItemList.Ignored;
        var action = method == HostMethods.ItemRetry ? NoticeOffer.Retry : hidden ? NoticeOffer.Restore : NoticeOffer.Ignore;
        var page = (Page<ItemInfo>)Notices(q).Value!;
        var rows = page.Items.Where(item => NoticeOffer.Row(item,hidden,action)).ToHashSet();
        if (method == HostMethods.ItemSetIgnored) {
            foreach (var row in rows.Where(r=>r.Code==EngineText.MutedItemCode)) muted.Remove((q.Pair,row.Path));
            var all = Items(q.Pair);
            for (var index=0; index<all.Count; index++)
                if (all[index].Hidden == hidden && rows.Contains(all[index].Item)) SetVisibility(all,index,!hidden);
        }
        return ApiResult.Success with { Value = new NoticeActionResult(new Dictionary<string,long> { [NoticeActionResult.Done] = rows.Count },null) };
    }

    private static void SetVisibility(List<(ItemInfo Item,bool Hidden)> notices,int index,bool hidden) {
        var item = notices[index].Item;
        notices[index] = (item with { Actions = hidden ? [NoticeOffer.Restore] : item.Version == null
            ? [NoticeOffer.Retry,NoticeOffer.Ignore,NoticeOffer.Mute] : [NoticeOffer.Retry,NoticeOffer.Ignore,NoticeOffer.DeleteRefusedVersion,NoticeOffer.Mute] },hidden);
    }
    private ApiResult Notices(ItemList q) {
        // Search matches paths, so a search leaves out the pair row, as the host's does.
        var listed=Items(q.Pair).Select(n=>muted.Contains((q.Pair,n.Item.Path))
            ? (Item:new ItemInfo(n.Item.Path,EngineText.MutedItemCode,EngineText.Get(TextKey.MutedItem),Actions:[NoticeOffer.Restore]),Hidden:true)
            : n).Where(n=>n.Hidden==(q.View==ItemList.Ignored)&&(q.Search==null||n.Item.Path?.Contains(q.Search,StringComparison.OrdinalIgnoreCase)==true)).Select(n=>n.Item).ToArray();
        // By Character, a row whose path Windows refuses is in the group of each refused part of its name, as the host groups its names rows.
        IEnumerable<string> Reasons(ItemInfo i)=>q.GroupBy==ItemList.ByCharacter && i.Code!=EngineText.MutedItemCode && i.Path!=null && global::SyncShark.Core.Contracts.PathNames.WindowsTarget(i.Path) is var (target,_)
            ? global::SyncShark.Core.Contracts.PathNames.WindowsParts(global::SyncShark.Core.Contracts.PathNames.Name(target)) : [i.Code??i.Text??string.Empty];
        // Like the host: ungrouped, the pair row then the item rows; grouped, one row per reason; a group lists its rows on one page.
        return new(ApiResult.Ok,new Page<ItemInfo>(q.GroupBy==null ? [..listed.Where(i=>i.Path==null),..listed.Where(i=>i.Path!=null)] : q.Group==null
            ? [..listed.Where(i=>i.Path!=null).SelectMany(i=>Reasons(i).Select(r=>(Reason:r,Item:i))).GroupBy(x=>x.Reason,x=>x.Item).Select(g=>new ItemInfo(null,g.Key,g.First().Text,Actions:[..g.First().Actions?.Where(a=>a!=NoticeOffer.DeleteRefusedVersion && a!=NoticeOffer.Mute)??[]],Count:g.Count()))]
            : [..listed.Where(i=>i.Path!=null&&Reasons(i).Contains(q.Group))],null));
    }
}
