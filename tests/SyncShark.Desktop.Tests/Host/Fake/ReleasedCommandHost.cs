using System.IO;
using EngineText = SyncShark.Core.Contracts.Text;
using PairDef = SyncShark.Core.Contracts.PairDef;
using SyncShark.Core.Contracts;
using SyncShark.Dropbox;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Release command boundary; all effects occur in fixture memory.</summary>
public sealed partial class ReleasedCommandHost : IStructuredHost
{
    private readonly Dictionary<string, PairInfo> pairs;
    private readonly Dictionary<string, AccountInfo> accounts = [];
    private readonly HashSet<(string Pair, string? Path)> muted = [];
    private readonly Dictionary<string, List<(ItemInfo Item, bool Hidden)>> items = [];
    private readonly FakeHostState state;

    /// <summary>A host with only the given pairs.</summary>
    public ReleasedCommandHost(IEnumerable<PairInfo> seed) : this(seed, new FakeHostState()) { }

    internal ReleasedCommandHost(IEnumerable<PairInfo> seed, FakeHostState state)
    {
        this.state = state;
        pairs = state.Pairs;
        foreach (var pair in seed) Put(pair);
    }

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
        set
        {
            state.StartupNotice = value;
            state.StartupRefused = value != null;
        }
    }

    /// <summary>Why commands cannot be sent; null when they can.</summary>
    public string? UnavailableReason => Present ? StartupRefusal : FakeHostText.HostCannotServe;

    /// <summary>Counts dispatched commands, excluding validation and pre-send failures.</summary>
    public int Sends { get; private set; }

    internal Pin? LastPin { get; private set; }

    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<PairInfo> Pairs
    {
        get { lock (state.Gate) return pairs.Values.Select(PairFacts).ToArray(); }
    }

    /// <summary>The host with the neutral sample pairs, runs and notices.</summary>
    public static ReleasedCommandHost Sample() => Sample(new FakeHostState());

    internal static ReleasedCommandHost Sample(FakeHostState state)
    {
        var sample = FakeHostSamples.Create();
        foreach (var run in sample.Runs) state.Runs[run.RunId] = run;
        var host = new ReleasedCommandHost([], state);
        foreach (var (pair, account, notices) in sample.Pairs)
        {
            host.Put(pair, account);
            host.Items(pair.Definition.Id).AddRange(notices.Select(n => (n, false)));
        }

        return host;
    }

    internal List<(ItemInfo Item, bool Hidden)> Items(string id) => items[id];

    private void Put(PairInfo pair, string? displayName = null)
    {
        var definition = pair.Definition;
        pairs[definition.Id] = pair;
        accounts.TryAdd(definition.ConnectionId, new(definition.ConnectionId, displayName, Provider: definition.Provider));
        items.TryAdd(definition.Id, []);
    }

    private PairInfo PairFacts(PairInfo pair)
    {
        var id = pair.Definition.Id;
        var count = Items(id).Count(n => !n.Hidden && !muted.Contains((id, n.Item.Path)));
        pair = pair with { Notices = count, ObservationAttached = pair.Running };
        var members = state.Runs.Values.Where(x => x.PairId == id).ToArray();
        if (members.Length == 0) return pair; // A pair seeded without fixture runs keeps the run facts it was given.
        var runs = members.Where(x => !x.IsAutoSync).ToArray();
        var ended = runs.Where(x => x.EndedAt.HasValue).ToArray();
        return pair with
        {
            CurrentLog = members.Where(x => x.IsLive).MinBy(x => x.StartedAt)?.RunId,
            Phase = members.Any(x => x.IsLive) ? nameof(PairPhase.Acting) : nameof(PairPhase.Idle),
            RunningFull = Span(runs.FirstOrDefault(x => x.IsLive)),
            LastEndedFull = Span(ended.MaxBy(x => x.EndedAt)),
            LastSuccessfulFullEnd = ended.Where(x => x.Completed).Max(x => x.EndedAt),
            HistoryReadable = true,
        };
    }

    private static RepairSpan? Span(FakeRunState? run) => run == null ? null
        : new(run.RunId, 0, run.IsLive ? null : run.Position, run.EndedAt, run.IsLive ? null : run.Outcome, run.StartedAt);

    private Task<ApiResult> ReadActivity(ActivityRequest request, Func<object?, Task> progress, CancellationToken ct)
    {
        var selected = Pairs.Where(p => ActivityReader.Selected(request, p.Definition)).ToArray();
        return new FakeRunService(state, new()).ReadActivity(request, selected, progress, ct);
    }

    /// <summary>Applies one command to the fixture and answers as the host would.</summary>
    public async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var refused = state.NotServing();
        if (refused?.Status == ApiResult.NotRunning) return refused;
        if (refused == null && input is Watch { Log: { } log } watch && state.Runs.TryGetValue(log, out var followed)) return await state.Wait(followed, watch.Position, ct);
        Sends++;
        if (refused != null) return refused;
        ApiResult reply;
        try
        {
            if (method == HostMethods.For<ActivityRequest>() && input is ActivityRequest request)
                reply = await ReadActivity(request, _ => Task.CompletedTask, ct);
            else if (method == HostMethods.For<ActivityRequest>() && input is ValueTuple<ActivityRequest, Func<object?, Task>> stream)
                reply = await ReadActivity(stream.Item1, stream.Item2, ct);
            else lock (state.Gate) reply = Apply(method, input);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or KeyNotFoundException)
        {
            reply = new(ApiResult.Faults.Invalid, Reason: e.Message);
        }

        if (LoseNextReply)
        {
            LoseNextReply = false;
            return new(ApiResult.Unknown);
        }

        // The engine catalog's own read/act kind decides which successful replies make watchers reload.
        var changes = ApiWire.IsAction(HostMethods.Changing.Contains(method), input) && input is not RepairPair;
        if (reply.IsOk() && changes) Changed?.Invoke();
        if (HoldReplies is { } hold) await hold.WaitAsync(ct).ConfigureAwait(false);
        return reply;
    }

    // One case per host method, as the host registers them; batch notice actions are told apart from plain notice reads by method.
    private ApiResult Apply<T>(string method, T input)
    {
        switch (input)
        {
            case FolderChildren folder when method == HostMethods.For<FolderChildren>():
                return ListFolders(folder);
            case PairUpdate update:
                return UpdatePair(update);
            case PairId cancel when method == HostMethods.PairCancelRepair:
                if (!pairs.TryGetValue(cancel.Id, out var target)) return new(ApiResult.Absent);
                return new(TryCancelRepair(target) ? ApiResult.Ok : ApiResult.Stale);
            case RepairPair repair:
                return Repair(pairs[repair.Id]);
            case SetPaused pause:
                SetPausedState(pause);
                break;
            case AccountId account:
                accounts.Remove(account.Id);
                return new(ApiResult.Ok, account);
            case AccountList query when method == HostMethods.For<AccountList>():
                return new(ApiResult.Ok, accounts.Values.Where(a => query.Id == null || a.Id == query.Id).ToArray());
            case Empty when method == HostMethods.For<AccountList>():
                return new(ApiResult.Ok, accounts.Values.ToArray());
            case Empty when method == HostMethods.DriveList:
                return new(ApiResult.Ok, accounts.Values.Select(a => new DriveStateRow(a.Id, null, false, null, null)).ToArray());
            case Empty when method == HostMethods.FailedSaves:
                return new(ApiResult.Ok, Array.Empty<FailedSaveRow>());
            case Empty when method == HostMethods.AccountConnect:
                var id = Guid.NewGuid().ToString("N");
                accounts.Add(id, new(id, Provider: DropboxProtocol.ProviderId));
                return new(ApiResult.Ok, new AccountId(id));
            case SetExclusion batch:
                return FolderBatch(batch);
            case AddPair add:
                return CreatePair(add);
            case RemovePair remove:
                pairs.Remove(remove.Id);
                items.Remove(remove.Id);
                muted.RemoveWhere(m => m.Pair == remove.Id);
                break;
            case AcceptRoots roots when !roots.ValidChoice():
                return new(ApiResult.Invalid);
            case AcceptRoots { Account: not null } roots:
                return MoveRoots(roots);
            case AcceptRoots roots:
                _ = pairs[roots.Id];
                break;
            case Pin pin when method == HostMethods.ItemPin:
                _ = pairs[pin.Pair];
                LastPin = pin;
                break;
            case ItemList list when method == HostMethods.For<ItemList>():
                return Notices(list);
            case ItemList { Group: not null } list when method == HostMethods.ItemRetry || method == HostMethods.ItemSetIgnored:
                return ApplyGroup(method, list);
            case DeleteRefusedVersion delete:
                if (muted.Contains((delete.Pair, delete.Path)) ||
                    Items(delete.Pair).RemoveAll(n => !n.Hidden && n.Item.Path == delete.Path && n.Item.Version == delete.Version) != 1) return new(ApiResult.Stale);
                break;
            case SetIgnored mute when mute.Mute || !mute.Ignored && mute.Notice == EngineText.MutedItemCode:
                return ApplyMute(mute) ? new(ApiResult.Ok) : new(ApiResult.Absent);
            case SetIgnored ignore:
                var notices = Items(ignore.Pair);
                var index = notices.FindIndex(n => n.Item.Path == ignore.Path && n.Hidden != ignore.Ignored);
                if (index < 0) return new(ApiResult.Absent);
                notices[index] = (notices[index].Item, ignore.Ignored);
                break;
            case EmptyBin bin:
                return new(ApiResult.Ok, bin.Preview ? Array.Empty<PrivateBinSize>() : null);
            case HostSettings:
                break;
            case ItemPath item:
                if (!Items(item.Pair).Any(n => n.Item.Path == item.Path && !n.Hidden)) return new(ApiResult.Absent);
                break;
            default:
                return new(ApiResult.Unsupported);
        }

        return new(ApiResult.Ok);
    }

    private static ApiResult Repair(PairInfo pair) => !pair.Running || pair.Definition.LastError != null
        ? new(ApiResult.Refused, Reason: pair.Definition.LastError ?? EngineText.Get(TextKey.PairNotSyncing, (TextArg.Pair, pair.Definition.Name)))
        : new(ApiResult.Ok, FakeHostSamples.RepairEnd);

    private ApiResult CreatePair(AddPair add)
    {
        if (!accounts.ContainsKey(add.Account)) return new(ApiResult.Refused, Reason: FakeHostText.AccountNotConnected);
        if (add.Ignores?.Any(i => i?.Value == null) == true) return new(ApiResult.Invalid, Refusal: TextKey.InvalidIgnoreValue);
        if (IgnoreRule.Edit([], null, add.Ignores ?? [], out var ignores) is { } invalid) return new(ApiResult.Refused, Refusal: invalid);
        var definition = new PairDef(Guid.NewGuid().ToString("N"), add.Name, add.Local, add.Remote, DropboxProtocol.ProviderId, add.Account,
            new([], ignores, FirstSyncs: [HostRules.FirstSync(add.FirstSync, add.OneSide)]) { GlobalIgnores = IgnoreRule.Defaults }, null, null);
        var scope = Scope(definition, add.Rows);
        if (add.Preview) return new(ApiResult.Ok, scope);
        definition = definition with { Rules = scope.Rules };
        Put(new(definition, true, null, 0, null, HistoryReadable: true));
        return new(ApiResult.Ok, definition);
    }

    private ApiResult MoveRoots(AcceptRoots move)
    {
        var pair = pairs[move.Id];
        var definition = pair.Definition;
        // The new places start afresh: no folder choices, no pending work and the first sync being accepted.
        var fresh = definition.Rules with { Exclusions = [], FirstSyncs = [HostRules.FirstSync(move.Differs, move.OneSide)], Removals = [], FirstSynced = false };
        var scope = Scope(definition with { Rules = fresh }, move.Rows);
        if (move.Preview) return new(ApiResult.Ok, scope);
        Put(pair with
        {
            Definition = definition with
            {
                Rules = scope.Rules, LocalRoot = move.Local ?? definition.LocalRoot, ConnectionId = move.Account!, RemoteRoot = move.Remote!,
            },
        });
        return new(ApiResult.Ok, pairs[move.Id].Definition);
    }

    // Only the state change lives here; the reply words stay with the dispatch that owns them.
    private bool TryCancelRepair(PairInfo target)
    {
        if (!target.CanCancelRepair) return false;
        Put(target with { CanCancelRepair = false, Phase = PairPhase.Observing.ToString(), Activity = null });
        return true;
    }

    private void SetPausedState(SetPaused change)
    {
        foreach (var entry in change.Id == null ? pairs.Values.ToArray() : [pairs[change.Id]])
        {
            var definition = entry.Definition with { Rules = entry.Definition.Rules with { Paused = change.Paused, ResumeAt = change.Paused ? change.ResumeAt : null } };
            Put(entry with { Definition = definition, Running = !change.Paused });
        }
    }

    private bool ApplyMute(SetIgnored change)
    {
        if (!change.Mute) return muted.Remove((change.Pair, change.Path));
        if (string.IsNullOrEmpty(change.Path) || !Items(change.Pair).Any(n => n.Item.Path == change.Path)) return false;
        muted.Add((change.Pair, change.Path));
        return true;
    }

    private ApiResult ListFolders(FolderChildren folder)
    {
        // A pair not created yet lists its chosen PC folder by absolute path.
        if (folder.Pair == null)
        {
            return folder.Side == "local" && Path.IsPathFullyQualified(folder.Path) ? ApiResult.Success with { Value = SampleChildren("") } : new(ApiResult.Invalid);
        }

        var config = pairs[folder.Pair].Definition;
        if (folder.Side is not ("local" or SetExclusion.Remote)) return new(ApiResult.Invalid);
        var contents = SampleChildren(folder.Path).Select(child =>
        {
            var path = PathNames.Child(folder.Path, child.Name);
            var rule = config.Rules.Exclusions.FirstOrDefault(r => PathNames.Same(r.Path, path));
            var appeared = rule is { Kept: not Kept.Both } && Items(config.Id).Any(n => n.Item.Path == path && n.Item.Appeared());
            var both = rule?.Kept == Kept.Both || appeared;
            var absent = rule != null && !both && (rule.Kept == Kept.Local) != (folder.Side == "local");
            return absent ? null : child with { NotSynced = both, Appeared = appeared };
        }).OfType<FolderChild>().ToArray();
        return ApiResult.Success with { Value = contents };
    }

    private ApiResult UpdatePair(PairUpdate update)
    {
        if (!update.ValidChange()) return new(ApiResult.Invalid);
        if (update.Ignores != null || update.IgnoreRuleDelta != null)
        {
            var current = pairs[update.Id];
            var rules = current.Definition.Rules;
            if (IgnoreRule.Edit(rules.Ignores, update.OriginalIgnores, update.Ignores ?? [update.IgnoreRuleDelta!.Rule],
                out var next, update.IgnoreRuleDelta?.Added) is { } error) return new(ApiResult.Refused, Refusal: error);
            if (!ReferenceEquals(next, rules.Ignores))
                Put(current with { Definition = current.Definition with { Rules = rules with { Ignores = next } } });
        }
        else
        {
            if (update.Name is { } name && string.IsNullOrWhiteSpace(name)) return new(ApiResult.Invalid);
            var old = pairs[update.Id];
            var definition = old.Definition;
            var rules = definition.Rules with
            {
                NewFilesOnlineOnly = update.NewFilesOnlineOnly ?? definition.Rules.NewFilesOnlineOnly,
                DropboxIcon = update.DropboxIcon ?? definition.Rules.DropboxIcon,
                FixWindowsNames = update.FixWindowsNames switch
                {
                    null => definition.Rules.FixWindowsNames,
                    PairUpdate.On => true,
                    PairUpdate.Off => false,
                    _ => null,
                },
            };
            pairs[update.Id] = old with { Definition = definition with { Name = update.Name ?? definition.Name, Rules = rules } };
        }

        return new(ApiResult.Ok, pairs[update.Id].Definition);
    }

    private ApiResult ApplyGroup(string method, ItemList query)
    {
        var hidden = query.View == ItemList.Ignored;
        var action = method == HostMethods.ItemRetry ? NoticeOffer.Retry : hidden ? NoticeOffer.Restore : NoticeOffer.Ignore;
        var page = (Page<ItemInfo>)Notices(query).Value!;
        var rows = page.Items.Where(item => NoticeOffer.Row(item, hidden, action)).ToArray();
        if (method == HostMethods.ItemSetIgnored)
        {
            foreach (var row in rows.Where(r => r.Code == EngineText.MutedItemCode)) muted.Remove((query.Pair, row.Path));
            var paths = rows.Select(r => r.Path).ToHashSet();
            var all = Items(query.Pair);
            for (var index = 0; index < all.Count; index++)
            {
                if (all[index].Hidden == hidden && paths.Contains(all[index].Item.Path)) all[index] = (all[index].Item, !hidden);
            }
        }

        return ApiResult.Success with { Value = new NoticeActionResult(new Dictionary<string, long> { [NoticeActionResult.Done] = rows.Length }, null) };
    }

    // Like the host: the pair row, then the item rows by key; grouped, one row per reason by its code; a group lists its rows on one page.
    private ApiResult Notices(ItemList query)
    {
        var listed = Listed(query);
        if (query.GroupBy == null)
        {
            return new(ApiResult.Ok, new Page<ItemInfo>(listed, null));
        }

        if (query.Group != null)
        {
            return new(ApiResult.Ok, new Page<ItemInfo>([.. listed.Where(i => Reasons(query, i).Contains(query.Group))], null));
        }

        var groups = listed.SelectMany(i => Reasons(query, i).Select(reason => (Reason: reason, Item: i))).GroupBy(x => x.Reason, x => x.Item)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        return new(ApiResult.Ok, new Page<ItemInfo>([.. groups.Select(GroupRow)], null));
    }

    private static ItemInfo GroupRow(IGrouping<string, ItemInfo> group)
    {
        // The pair's own notice counts, but offers no action.
        var item = group.FirstOrDefault(i => i.Path != null);
        var actions = item?.Actions?.Where(a => a != NoticeOffer.DeleteRefusedVersion && a != NoticeOffer.Mute) ?? [];
        return new(null, group.Key, group.First().Text, Actions: item == null ? null : [.. actions], Count: group.Count());
    }

    // Search matches paths, so a search leaves out the pair row, as the host's does. An ignored row offers Restore only.
    private ItemInfo[] Listed(ItemList query) => Items(query.Pair)
        .Select(n => muted.Contains((query.Pair, n.Item.Path))
            ? (Item: new ItemInfo(n.Item.Path, EngineText.MutedItemCode, EngineText.Get(TextKey.MutedItem), Actions: [NoticeOffer.Restore]), Hidden: true)
            : n.Hidden ? n with { Item = n.Item with { Actions = [NoticeOffer.Restore], Version = null } } : n)
        .Where(n => n.Hidden == (query.View == ItemList.Ignored) &&
            (query.Search == null || n.Item.Path?.Contains(query.Search, StringComparison.OrdinalIgnoreCase) == true))
        .Select(n => n.Item)
        .OrderBy(i => i.Path == null ? null : PathNames.Key(i.Path), StringComparer.Ordinal)
        .ToArray();

    // By Character, a row whose path Windows refuses is in the group of each refused part of its name, as the host groups its names rows.
    private static IEnumerable<string> Reasons(ItemList query, ItemInfo item) =>
        query.GroupBy == ItemList.ByCharacter && item.Code != EngineText.MutedItemCode && item.Path != null && WindowsNames.WindowsTarget(item.Path) is var (target, _)
            ? WindowsNames.WindowsParts(PathNames.Name(target))
            : [item.Code ?? item.Text ?? string.Empty];
}
