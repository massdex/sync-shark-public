using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;

namespace SyncShark.Host;

/// <summary>Adds a pair of folders, and accepts or changes the folders of an existing pair.</summary>
internal static class PairEndpoints
{
    // saved is the pair a restore brings back, maybe into another folder: its rules are set before the new one can start.
    // Its ignore rules are checked but keep their spelling: preparing a saved one again can change what it matches.
    internal static async Task<ApiResult> Add(Host host,AddPair p,CancellationToken ct,PairDef? saved = null) {
        if (string.IsNullOrWhiteSpace(p.Name)) return new(ApiResult.Invalid,Refusal:TextKey.PairNameRequired);
        if (!host.LocalFiles.RootExists(p.Local) || !Path.IsPathFullyQualified(p.Local)) throw new InvalidDataException(Text.Get(TextKey.LocalRootMissing,(TextArg.Path,p.Local)));
        if (p.Ignores?.Any(i => i == null || i.Value == null) == true) return new(ApiResult.Invalid,Refusal:TextKey.InvalidIgnoreValue);
        var service = Service(p.Account);
        if (p.RemoteRootId != null && service != PairDef.GoogleDrive) return new(ApiResult.Invalid);
        var (policy,oneSide) = FolderStatePlan.Choices(p.FirstSync,p.OneSide,host.Settings);
        if (IgnoreRule.Edit([],null,p.Ignores ?? [],out var ignores) is {} error) return new(ApiResult.Refused,Refusal:error);
        var pair = new PairDef(ResourceNames.NewId(),p.Name,PathNames.NormalizeLocalPath(p.Local),DropboxRoot(p.Remote),
            service,p.Account,(saved?.Rules ?? new([],ignores)) with { GlobalIgnores = host.AppSettings!.Ignores, FirstSyncs = [Whole(service,new("",policy,oneSide))] },null,null) { RemoteRootId = p.RemoteRootId };
        var scope = NewScope(host, pair, p.Rows);
        if (p.Preview) return new(ApiResult.Ok,scope);
        if (host.Paired(pair) is {} paired) return paired; // Before the download below: a pair that is not added changes nothing.
        var (reader,_,source) = await host.Providers.ProviderAsync(pair,ct);
        var (roots, type) = await Host.ReadRootsAsync(host.LocalFiles,pair.LocalRoot,pair.RemoteRoot,reader,ct);
        pair = pair with { Roots = roots, LocalDriveType = type };
        // What Dropbox's own app ignores stays out of a new pair, unless the user chose a state for that very item.
        var ignored = service == PairDef.GoogleDrive ? [] : (await host.LocalFiles.IgnoredByDropboxAsync(pair,ct)).Where(path => p.Rows?.Any(row => PathNames.Same(row.Path,path)) != true &&
            saved?.Rules.Exclusions.Any(rule => PathNames.Same(rule.Path,path)) != true).ToArray();
        if (ignored.Length != 0) scope = NewScope(host, pair, [.. p.Rows ?? [], .. ignored.Select(path => new FolderStateChange(path,FolderStateChange.NotSynced))]);
        pair = pair with { Rules = scope.Rules };
        var interrupted = ClientText.Service(pair) is ClientKey.GoogleDrive
            ? new ApiResult(ApiResult.Refused, Reason: ClientText.Get(ClientKey.DriveAddInterrupted))
            : new ApiResult(ApiResult.Refused, Refusal: TextKey.PairAddInterrupted);
        // The pairs whose folder the new one holds stop having online-only files.
        if (await host.Download(pair,false,false,p.Download,ct) is {} question) return question;
        var added = await host.Mutate(async () => {
            if (!host.Providers.StillBound(pair,source)) return interrupted;
            if ((host.Paired(pair) ?? (saved == null ? null : host.Paired(saved))) is {} paired) return paired; // Another request can have added it, or the saved pair itself, since.
            var inherited = host.AppSettings!.Ignores;
            var own = pair.Rules.Ignores;
            if (saved?.Rules.GlobalIgnores is { } sourceRules)
            {
                var missing = sourceRules.Except(inherited, IgnoreRule.ByKindAndValue).Except(own, IgnoreRule.ByKindAndValue);
                own = IgnoreRule.Ordered(own.Concat(missing));
            }
            pair = pair with { Rules = pair.Rules with { GlobalIgnores = inherited, Ignores = own } };
            await host.Add(pair,ct,p.Download);
            host.Changes.Changed();
            return new(ApiResult.Ok,host.Store!.Pairs.Find(pair.Id)!);
        },ct);
        return added.Status == ApiResult.NotReady ? interrupted : added; // Its text also names a host that began stopping.
    }
    private static string Service(string account) => Connections.IsGoogle(account) ? PairDef.GoogleDrive : DropboxProtocol.ProviderId;
    // Google Drive cannot say what was deleted before the pair began, so nothing on the PC may be taken for such a deletion.
    private static FirstSyncRange Whole(string service, FirstSyncRange first) =>
        service == PairDef.GoogleDrive && first.OneSide == OneSidePolicy.RespectDeletes ? first with { OneSide = OneSidePolicy.KeepEverything } : first;
    // The name stays as Dropbox has it: only the names of the items synced to this device have to suit the device.
    private static string DropboxRoot(string remote) => !remote.StartsWith('/') ? throw new InvalidDataException(Text.Get(TextKey.DropboxPathInvalid,(TextArg.Path,remote))) :
        remote.Trim('/').Length == 0 ? "/" : AccountBrowser.FilePath(string.Join('/',remote.Split(['/','\\'],StringSplitOptions.RemoveEmptyEntries)));
    private static FolderStates NewScope(Host host, PairDef pair, FolderStateChange[]? changes) {
        var rows = (changes ?? []).Select(c => FolderStatePlan.Parse(c, host.Settings)).ToArray();
        if (rows.Any(r => r.Notice != null || r.Target == null && !r.Synced)) throw new ArgumentException(nameof(changes));
        var plan = new FolderStatePlan(pair, _ => null, host.Settings.Clock.GetUtcNow()).Apply(rows, new(new HashSet<string>(), new HashSet<string>(), _ => []));
        return new(plan.Rows, plan.Rules);
    }

    internal static async Task<ApiResult> AcceptRoots(Host host, AcceptRoots request, FirstSyncRange? first, CancellationToken ct) {
        var id = request.Id;
        PairDef Current() => host.Store?.Pairs.Find(id) ?? throw new InvalidDataException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id)));
        var original = Current();
        var changed = new ApiResult(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest);
        if(request.ExpectedRoots!=null && request.ExpectedRoots!=original.Roots) return changed;
        if (request.Local != null && !Path.IsPathFullyQualified(request.Local)) throw new ArgumentException(nameof(request.Local));
        var target = original with { LocalRoot = request.Local is {} local ? PathNames.NormalizeLocalPath(local) : original.LocalRoot,
            ConnectionId = request.Account ?? original.ConnectionId, RemoteRoot = request.Remote is {} remote ? DropboxRoot(remote) : original.RemoteRoot,
            Provider = request.Account is {} account ? Service(account) : original.Provider, RemoteRootId = request.Account != null ? request.RemoteRootId : original.RemoteRootId };
        if (request.RemoteRootId != null && target.Provider != PairDef.GoogleDrive) return new(ApiResult.Invalid);
        if (request.RemoteRootId != null && request.RemoteRootId != target.RemoteRootId) return changed; // Kept folders are the ones the user saw.
        if (first != null) first = Whole(target.Provider,first);
        bool moved = !target.SameEndpoints(original);
        if (!moved && (request.Account != null || request.Local != null)) {
            if (request.Preview || request.Rows != null) throw new InvalidDataException(ApiResult.Stale);
            return new(ApiResult.Ok,original);
        }
        if (moved) {
            if (first is not { Path.Length: 0 }) throw new ArgumentException(nameof(first));
            target = target with { Rules = original.Rules with { Exclusions = [], FirstSyncs = [first], Removals = [], FirstSynced = false } };
            var scope = NewScope(host, target, request.Rows);
            if (request.Preview) return new(ApiResult.Ok,scope);
            if (host.Paired(target) is {} paired) return paired; // Before the download below: a pair that does not move changes nothing.
            target = target with { Rules = scope.Rules };
        } else if (request.Rows != null || request.Preview) throw new ArgumentException(nameof(request.Rows));
        var (reader,_,source) = await host.Providers.ProviderAsync(target,ct);
        var sample = await Host.ReadRootsAsync(host.LocalFiles,target.LocalRoot,target.RemoteRoot,reader,ct);
        if (await host.Download(target,false,first != null || original.Roots != sample.Roots,request.Download,ct) is {} question) return question;
        return await host.Mutate(async () => {
            var pair = Current();
            if (!host.Providers.StillBound(target,source) || !pair.SameEndpoints(original) || pair.Roots != original.Roots) return changed;
            if (moved && host.Paired(target) is {} paired) return paired; // Another request can have paired them since.
            await host.Root(moved ? target with { LocalDriveType = sample.Type, Rules = pair.Rules with { Exclusions = target.Rules.Exclusions, FirstSyncs = [first!], Removals = target.Rules.Removals, FirstSynced = false } } : pair,first,sample,ct,request.Download);
            host.Changes.Changed();
            return new(ApiResult.Ok,Current());
        },ct);
    }
}
