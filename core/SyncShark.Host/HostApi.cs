using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Binds the catalog to the handlers the current host actually serves.</summary>
public sealed partial class HostApi
{
    internal readonly string instance = ResourceNames.NewId();
    private const string HostGet = nameof(HostGet);
    private readonly Dictionary<string, (string Key, Func<JsonElement,Func<object?,Task>,CancellationToken,Task<ApiResult>> Handle)> routes = new(StringComparer.Ordinal);
    private readonly Host host;
    private readonly Commands commands;
    private readonly Dictionary<string,JsonElement> rows;
    /// <summary>Serves the host's operations; a pipe server or an app in the same process calls it.</summary>
    public HostApi(Host host, Commands commands)
    {
        this.host = host;
        this.commands = commands;
        rows = Catalog();
        Bind<PageFrom>("PairList", (p,ct) => Page(Pairs(p,ct),ct));
        BindProgress<FolderChildren>("FolderChildren", Children);
        BindProgress<CreateFolder>(nameof(CreateFolder),(p,_,ct)=>Create(p,ct),body=>CreateLocal(ApiWire.Input<CreateLocalFolder>(body)));
        BindReads();
        BindFiles();
        Bind<Empty>(HostGet, (_,_) => { var generation = host.Generation; return Task.FromResult(new ApiResult(ApiResult.Ok, new HostInfo(instance, ApiWire.Version, routes.Keys.ToArray(), host.StartupState, host.Refusal,generation,host.AppSettings) {SupportsActivityWatch=true})); });
        Bind<EmptyBin>(CommandKeys.BinEmpty, EmptyPrivateBin);
        Bind<Empty>(CommandKeys.HostStop, (_,_) => { host.StopIntake(); return Task.FromResult(new ApiResult(ApiResult.Ok)); });
        Bind<PairId>("PairGet", async (p,ct) => new(ApiResult.Ok, await Info(await Pair(p.Id,ct),p.DefinitionOnly,ct)));
        Bind<SetPaused>("PairSetPaused", (p,ct) => Mutate(async () => {
            await host.Pause(p.Id == null ? null : await Pair(p.Id,ct),p.Paused,ct,p.ResumeAt);
            return new(ApiResult.Ok);
        },ct));
        Bind<PairUpdate>("PairUpdate", Update);
        Bind<SetExclusion>("PairSetExclusion", Exclude);
        Bind<AcceptRoots>("PairAcceptRoots", Roots);
        Bind<ItemPath>("ItemRetry", (p,ct) => Mutate(async () => { await Pair(p.Pair,ct); return new(await host.Retry(p.Pair,NoticePath(p.Path,p.Notice),ct,p.Notice) ? ApiResult.Ok : ApiResult.Absent); },ct));
        Bind<SetIgnored>("ItemSetIgnored", (p,ct) => Mutate(async () => { await Pair(p.Pair,ct); return new(await host.Store!.Pairs.IgnoreAsync(p.Pair,NoticePath(p.Path,p.Notice),ct,p.Ignored,p.Notice) ? ApiResult.Ok : ApiResult.Absent); },ct));
        Bind<Pin>("ItemPin", (p,ct) => Mutate(async () => { host.Pin(await Pair(p.Pair,ct),PathNames.NormalizeCommandPath(p.Path),p.Pinned); return new(ApiResult.Ok); },ct));
        Bind<DeleteRefusedVersion>("ItemDeleteRefusedVersion", Delete);
        Bind<ItemRename>("ItemRename", RenameItems);
        Bind<HostSettings>("HostSetSettings", (p,ct) => Mutate(async () => { await host.SetAppSettings(p,ct); return new(ApiResult.Ok); },ct));
        Bind<AccountList>("AccountList",(p,ct) => commands.Accounts(ct,p.Id));
        Bind<Empty>("AccountConnect",(_,ct) => commands.Connect(host,ct));
        Bind<AccountId>("AccountDisconnect",async (p,ct) => await commands.Disconnect(host,p.Id,ct) is {} reason ? new(ApiResult.Partial,p,reason) : new(ApiResult.Ok,p));
        Bind<RemovePair>("PairRemove",(p,ct) => Mutate(async () => { await Pair(p.Id,ct); var result = await host.Remove(p.Id,p.Choice,ct); return new(result.Choices == null ? ApiResult.Ok : ApiResult.Choice,result); },ct));
        Bind<AddPair>("PairAdd",async (p,ct) => string.IsNullOrWhiteSpace(p.Name) ? new(ApiResult.Invalid,Refusal:TextKey.PairNameRequired) : await commands.Add(host,p,ct));
        BindProgress<RepairPair>("PairRepair",Repair);
        if (rows.Count != 0) throw new InvalidDataException(string.Join(",",rows.Keys));
    }
    // A notice action names its row by the stored inventory path, which a command path may refuse (a top-level drive-like name).
    internal static string NoticePath(string path,string? notice) => notice == null ? PathNames.NormalizeCommandPath(path) : PathNames.NormalizeInventoryPath(path);
    private void BindReads() {
        BindProgress<ItemSearch>(nameof(ItemSearch), Search);
        BindProgress<FolderChanges>(nameof(FolderChanges), Changes);
        Bind<ItemThumbnails>(nameof(ItemThumbnails), Thumbnails);
        Bind<ItemList>("ItemList", ListItems);
        Bind<Watch>(CommandKeys.HostWatch,async (p,ct) => new(ApiResult.Ok,await host.Watch(p,ct)));
        Bind<RunList>("RunList",async (p,ct) => { await Pair(p.Pair,ct); return await Page(host.Runs(p,ct),ct); });
        Bind<RunLines>("RunLines",async (p,ct) => { await Pair(p.Pair,ct); return await host.Lines(p,ct); });
    }
    private void Bind<T>(string key, Func<T,CancellationToken,Task<ApiResult>> handler) where T : class {
        BindProgress<T>(key,(p,_,ct) => handler(p,ct));
    }
    private void BindProgress<T>(string key,Func<T,Func<object?,Task>,CancellationToken,Task<ApiResult>> handler, Func<JsonElement,ApiResult>? selectedFolder=null) where T : class {
        if (!rows.Remove(key, out var row)) throw new InvalidDataException(key);
        var act = CliCatalogResource.ChangesState(row.GetProperty("kind").GetString());
        routes.Add(row.GetProperty("method").GetString()!,(key,async (body,progress,ct) => {
            // PC picker actions use an absolute parent, not an account. Decode the whole variant strictly;
            // the picker refreshes its own listing, and no host account or pair setting has changed.
            if(selectedFolder!=null && body.ValueKind==JsonValueKind.Object && body.TryGetProperty(CreateLocalFolder.ParentField,out _)) {
                try { return selectedFolder(body); }
                catch(Exception e) when(LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { return new ApiResult(ApiResult.Failed,Reason:e.Message); }
            }
            var input = ApiWire.Input<T>(body); var result = await handler(input,progress,ct);
            // A preview changes nothing, so it does not make watchers reload.
            if (act && input is not (EmptyBin { Preview: true } or ItemRename { Preview: true } or SetExclusion { Preview: true }) && result.Status is ApiResult.Ok or ApiResult.Partial) host.Changed(); return result;
        }));
    }
    private static Dictionary<string,JsonElement> Catalog() {
        using var doc = CliCatalogResource.Load(typeof(Text).Assembly, ResourceNames.Cli);
        var rows = doc.RootElement.GetProperty("operations").EnumerateArray().ToDictionary(x => x.GetProperty("key").GetString()!, x => x.Clone());
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var commandsInCatalog = doc.RootElement.GetProperty("commands").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ToHashSet();
        foreach (var row in rows.Values) foreach (var alias in row.GetProperty("cli").EnumerateArray())
            if (alias.GetString() is not {} key || !commandsInCatalog.Contains(key) || !aliases.Add(key)) throw new InvalidDataException(nameof(aliases));
        return rows;
    }
    private async Task<ApiResult> Update(PairUpdate p,CancellationToken ct) {
        if ((p.Name != null ? 1 : 0) + (p.Ignores != null ? 1 : 0) + (p.IgnoreRuleDelta != null ? 1 : 0) + (p.DropboxIcon.HasValue ? 1 : 0) + (p.NewFilesOnlineOnly.HasValue ? 1 : 0) + (p.FixWindowsNames != null ? 1 : 0) != 1) return new(ApiResult.Invalid);
        return await Mutate(() => Apply(p,ct),ct);
    }
    private async Task<ApiResult> Apply(PairUpdate p,CancellationToken ct) {
        var pair = await Pair(p.Id,ct);
        if (p.Ignores?.Any(i => i == null || i.Value == null) == true) return new(ApiResult.Invalid);
        if (p.FixWindowsNames is {} fix) {
            var rules = pair.Rules with { FixWindowsNames = fix switch { PairUpdate.AsApp => null, PairUpdate.On => true, PairUpdate.Off => false, _ => throw new ArgumentException(nameof(p.FixWindowsNames)) } };
            await host.Store!.Pairs.SetRulesAsync(p.Id,rules,ct); // The loop reads its rules each turn; no Repair is asked.
            if (!pair.Rules.FixesNames(host.FixWindowsNames) && rules.FixesNames(host.FixWindowsNames)) await host.NameNoticesDue(pair,ct);
        }
        else if (p.IgnoreRuleDelta is {} delta) await host.Rules(pair,ApplyIgnoreRule(pair.Rules,delta),ct);
        else if (p.Name != null || p.DropboxIcon.HasValue) {
            if (p.Name is {} name) {
                if (string.IsNullOrWhiteSpace(name)) return new(ApiResult.Invalid,Refusal:TextKey.PairNameRequired);
                await host.Store!.Pairs.SetNameAsync(p.Id,name,ct);
            } else await host.Store!.Pairs.SetDropboxIconAsync(p.Id,p.DropboxIcon!.Value,ct);
            var saved = await Pair(p.Id,ct);
            host.RefreshIcon(saved);
            return new(ApiResult.Ok,saved);
        } else await host.Rules(pair,p.Ignores != null ? pair.Rules with { Ignores = IgnoreRule.Normalize(p.Ignores) } : pair.Rules with { NewFilesOnlineOnly = p.NewFilesOnlineOnly!.Value },ct);
        return new(ApiResult.Ok,await Pair(p.Id,ct));
    }
    private Task<ApiResult> Exclude(SetExclusion p,CancellationToken ct) => Mutate(async () => {
        var pair = await Pair(p.Id,ct); if(p.ExpectedRoots!=null && pair.Roots!=p.ExpectedRoots) return new(ApiResult.Stale); var rows = p.Rows ?? throw new ArgumentException(nameof(p.Rows)); string? next = null;
        if (p.GroupBy != null || p.Group != null || p.Search != null) {
            // A whole group is previewed from one page of its rows; a page with a Next means the group does not fit one step.
            if (!p.Preview || rows.Count != 0 || p.Group == null) throw new ArgumentException(nameof(p.Group));
            var listed = await Page(Items(pair,new(p.Id,ItemList.Notices,GroupBy:p.GroupBy,Group:p.Group,Search:p.Search),ct),ct);
            if (listed.Value is not Page<ItemInfo> page) return listed;
            rows = [.. page.Items.Select(i => new FolderStateChange(i.Path!,p.State,Notice:i.Code))]; next = page.Next;
        }
        var saved = await host.SaveFolders(pair,rows,p.Preview,ct,p.Siblings);
        if (p.Group == null && rows.All(r => r.Notice == null)) return new(ApiResult.Ok,saved);
        // A notice Save replies without the rules: Preview with its outcome rows, Confirm with a count per outcome word.
        return new(ApiResult.Ok,p.Preview ? new Page<FolderStateOutcome>(saved.Rows,next) : Host.NoticeResult(saved.Rows));
    },ct);
    private async Task<ApiResult> Roots(AcceptRoots p,CancellationToken ct) {
        // A pair moves to another account only with its Dropbox folder there, and only by starting afresh.
        if (!p.ValidChoice()) return new(ApiResult.Invalid);
        var (differs,oneSide) = FolderStatePlan.Choices(p.Differs,p.OneSide,host.Settings);
        await Pair(p.Id,ct); return new(ApiResult.Ok,await Commands.AcceptRoots(host,p,p.Choice == OptionKeys.KeepValue ? null : new FirstSyncRange("",differs,oneSide),ct));
    }
    private async Task<ApiResult> Delete(DeleteRefusedVersion p,CancellationToken ct) {
        var pair = await Pair(p.Pair,ct); var path = PathNames.NormalizeCommandPath(p.Path);
        if (host.Store!.Pairs.VisibleNotice(p.Pair,path) is not {} row) return new(ApiResult.Stale);
        try { await Commands.DeleteNotice(host,pair,row,p.Version,ct); return new(ApiResult.Ok); } catch (InvalidDataException e) { return new(ApiResult.Stale,Reason:e.Message); }
    }
    private async Task<ApiResult> Repair(RepairPair p,Func<object?,Task> progress,CancellationToken ct) {
        Task<RunEvent?>? waiting = null;
        await host.Gate.WaitAsync(ct);
        try {
            if (host.StartupState != HostInfo.Ready) return new(ApiResult.NotReady,Reason:host.Refusal);
            var pair = await Pair(p.Id,ct);
            if (pair.LastError == nameof(TextKey.FailDriveRestored)) return new(ApiResult.Refused,Reason:Text.Get(TextKey.FailDriveRestored));
            if (!pair.Rules.Paused) await host.Launch(pair,ct,requested:true,onRunner:(log,loop) =>
                waiting = new LiveOutput().FollowAsync(log,() => loop.RequestRepair(),p.ShowFiles,e=>progress(e),host.Settings,log.Ended,ct));
            if (waiting == null) return new(ApiResult.Refused,Reason:(pair.Rules.Paused ? null : host.HoldReason) ?? pair.LastError ?? Text.Get(TextKey.PairNotSyncing,(TextArg.Pair,p.Id)));
        } finally { host.Gate.Release(); }
        var end = await waiting;
        if (end is {} terminal) return new(terminal.SuccessfulRepairEnd ? ApiResult.Ok : ApiResult.Failed,terminal);
        await host.Gate.WaitAsync(ct);
        try {
            return host.Store?.Pairs.Find(p.Id) is { LastError: {} error } pair
                ? new(ApiResult.Refused,Reason:Render.Reason(pair,error)) : new(ApiResult.Failed,Reason:RepairPair.MemberEnded);
        } finally { host.Gate.Release(); }
    }
    private Task<ApiResult> EmptyPrivateBin(EmptyBin request,CancellationToken ct) => Mutate(async () => {
        if (host.LocalFiles.EmptyBin is not {} empty) return new(ApiResult.Unsupported);
        if (request.Preview) return new(ApiResult.Ok);
        try { await empty(ct); }
        // The port may have removed entries before it observed cancellation or a file error.
        catch (Exception e) when (e is OperationCanceledException || LocalErrors.IsFileFailure(e)) { return new(ApiResult.Unknown); }
        return new(ApiResult.Ok);
    },ct);
    private Task<PairDef> Pair(string id,CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(host.Store?.Pairs.Find(id) ?? throw new KeyNotFoundException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id)))); }
    private async Task<ApiResult> Mutate(Func<Task<ApiResult>> apply,CancellationToken ct) {
        await host.Gate.WaitAsync(ct);
        try { return host.StartupState == HostInfo.Ready ? await apply() : new(ApiResult.NotReady,Reason:host.Refusal); }
        finally { host.Gate.Release(); }
    }
    /// <summary>Answers one typed call in process, off the caller's thread, with the reply a pipe client gets: outputs reach progress as the pipe client
    /// sees them and, without progress, a paged listing's pages join its rows. A call cancelled before it starts throws and changes nothing.</summary>
    public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default,Func<JsonElement,Task>? progress = null) {
        var frame = ApiWire.CallFrame(method,input,instance);
        var pages = ListingPages.For(input,progress != null); var whole = true;
        Func<object?,Task>? outputs = progress != null ? output => progress(JsonSerializer.SerializeToElement(output,ApiWire.Json))
            : pages != null ? output => { whole &= pages.Add(JsonSerializer.SerializeToUtf8Bytes(output,ApiWire.Json)); return Task.CompletedTask; } : null;
        // Host work, such as building an account's provider, may block; an app's UI thread gets the task back at once. A cancelled call never dispatches.
        var result = await Task.Run(() => Call(frame,ct,outputs),ct).ConfigureAwait(false);
        var reply = JsonSerializer.Deserialize<ApiResult>(ApiWire.ResultFrame(result).AsSpan(1),ApiExchange.Reply)!;
        return pages == null ? reply : whole && pages.Join(reply) is {} joined ? joined : new(ApiResult.Unknown);
    }
    /// <summary>Answers one call frame; progress receives each output before the result.</summary>
    public async Task<ApiResult> Call(byte[] frame,CancellationToken ct,Func<object?,Task>? progress = null) {
        try {
            using var doc = JsonDocument.Parse(frame.AsMemory(1)); var call = ApiWire.Input<ApiCall>(doc.RootElement);
            if (call.Version != ApiWire.Version || !routes.TryGetValue(call.Method,out var route)) return new(ApiResult.Unsupported);
            if (call.Instance != instance && (route.Key != HostGet || call.Instance != null)) return new(ApiResult.Stale);
            if (route.Key is not (HostGet or CommandKeys.HostStop or CommandKeys.HostWatch) && host.StartupState != HostInfo.Ready) return new(ApiResult.NotReady,Reason:host.Refusal);
            return await route.Handle(call.Params,progress ?? (_ => Task.CompletedTask),ct);
        } catch (KeyNotFoundException e) { return new(ApiResult.Absent,Reason:e.Message); }
        catch (InvalidDataException e) { return new(ApiResult.Refused,Reason:e.Message); }
        catch (ArgumentException e) { return new(ApiResult.Invalid,Reason:e.Message); }
        catch (Exception e) when (e is JsonException or FormatException) { return new(ApiResult.Invalid); }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { return new(ApiResult.Failed,Reason:RunLog.FailureTag(e),Refusal:TextKey.RequestFailed); }
    }
}
