using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Binds the catalog to the handlers the current host actually serves.</summary>
public sealed partial class HostApi
{
    private readonly HostDispatch dispatch;
    internal string instance => dispatch.instance;
    private readonly Host host;
    private readonly Commands commands;
    /// <summary>Serves the host's operations; a pipe server or an app in the same process calls it.</summary>
    public HostApi(Host host, Commands commands)
    {
        this.host = host;
        this.commands = commands;
        dispatch = new(host);
        dispatch.Bind<PageFrom>("PairList", (p,ct) => Page(Pairs(p,ct),ct));
        dispatch.BindProgress<FolderChildren>("FolderChildren", Children);
        dispatch.BindProgress<CreateFolder>(nameof(CreateFolder),(p,_,ct)=>Create(p,ct),body=>CreateLocal(ApiWire.Input<CreateLocalFolder>(body)));
        BindReads();
        BindDropbox();
        BindFiles();
        dispatch.Bind<Empty>(HostDispatch.HostGet, (_,_) => { var generation = host.Generation; return Task.FromResult(new ApiResult(ApiResult.Ok, new HostInfo(instance, ApiWire.Version, dispatch.Methods, host.StartupState, host.Refusal,generation,host.AppSettings) {SupportsActivityWatch=true})); });
        dispatch.Bind<EmptyBin>(CommandKeys.BinEmpty, EmptyPrivateBin);
        dispatch.Bind<Empty>(CommandKeys.HostStop, (_,_) => { host.StopIntake(); return Task.FromResult(new ApiResult(ApiResult.Ok)); });
        dispatch.Bind<PairId>("PairGet", async (p,ct) => new(ApiResult.Ok, await Info(await Pair(p.Id,ct),p.DefinitionOnly,ct)));
        dispatch.Bind<SetPaused>("PairSetPaused", (p,ct) => Mutate(async () => {
            await host.Pause(p.Id == null ? null : await Pair(p.Id,ct),p.Paused,ct,p.ResumeAt);
            return new(ApiResult.Ok);
        },ct));
        dispatch.Bind<PairUpdate>("PairUpdate", Update);
        dispatch.Bind<SetExclusion>("PairSetExclusion", Exclude);
        dispatch.Bind<AcceptRoots>("PairAcceptRoots", Roots);
        dispatch.BindProgress<ItemPath>("ItemRetry", (p,_,ct) => Mutate(async () => { await Pair(p.Pair,ct); return new(await host.Retry(p.Pair,NoticePath(p.Path,p.Notice),ct,p.Notice) ? ApiResult.Ok : ApiResult.Absent); },ct),
            noticeBatch: (method,p,ct) => ApplyNoticeBatch(method, p, retry: true, ct));
        dispatch.BindProgress<SetIgnored>("ItemSetIgnored", (p,_,ct) => Mutate(async () => { await Pair(p.Pair,ct); return new(await host.Store!.Pairs.IgnoreAsync(p.Pair,NoticePath(p.Path,p.Notice,p.Mute),ct,p.Ignored,p.Notice,p.Mute) ? ApiResult.Ok : ApiResult.Absent); },ct),
            noticeBatch: (method,p,ct) => ApplyNoticeBatch(method, p, retry: false, ct));
        dispatch.Bind<Pin>("ItemPin", (p,ct) => Mutate(async () => { host.Pin(await Pair(p.Pair,ct),PathNames.NormalizeCommandPath(p.Path),p.Pinned); return new(ApiResult.Ok); },ct));
        dispatch.Bind<DeleteRefusedVersion>("ItemDeleteRefusedVersion", Delete);
        dispatch.Bind<ItemRename>("ItemRename", RenameItems);
        dispatch.Bind<HostSettings>("HostSetSettings", (p,ct) => Mutate(async () => { await SetAppSettings(p,ct); return new(ApiResult.Ok); },ct));
        dispatch.Bind<AccountList>("AccountList",(p,ct) => commands.Accounts(ct,p.Id));
        dispatch.Bind<Empty>("AccountConnect",(_,ct) => commands.Connect(host,ct));
        dispatch.Bind<AccountId>("AccountDisconnect",async (p,ct) => await commands.Disconnect(host,p.Id,ct) is {} reason ? new(ApiResult.Partial,p,reason) : new(ApiResult.Ok,p));
        dispatch.Bind<RemovePair>("PairRemove", Remove);
        dispatch.Bind<AddPair>("PairAdd",async (p,ct) => string.IsNullOrWhiteSpace(p.Name) ? new(ApiResult.Invalid,Refusal:TextKey.PairNameRequired) : await commands.Add(host,p,ct));
        dispatch.BindProgress<RepairPair>("PairRepair",Repair);
        dispatch.Bind<PairId>("PairCancelRepair",CancelRepair);
        dispatch.CheckCatalog();
    }
    private async Task SetAppSettings(HostSettings p, CancellationToken ct)
    {
        if (p.RecycleBinTrimDays is < 1) throw new ArgumentException(nameof(p.RecycleBinTrimDays));
        var store = await host.OpenStore(ct);
        var current = store.AppSettings;
        var fixNames = p.FixWindowsNames ?? current.FixWindowsNames;
        var turnedOn = !current.FixWindowsNames && fixNames
            ? (await host.List(ct)).Where(pair => pair.Rules.FixWindowsNames == null).Select(pair => pair.Id).ToArray() : [];
        await store.SetAppSettingsAsync(fixNames, p.Theme ?? current.Theme, p.StatusIcons ?? current.StatusIcons,
            p.RecycleBinTrimDays ?? current.RecycleBinTrimDays, ct, turnedOn);
        foreach (var id in turnedOn) host.Loop(id)?.Wake();
    }

    // A notice action names its row by the stored inventory path, which a command path may refuse (a top-level drive-like name).
    internal static string NoticePath(string path,string? notice,bool mute = false) => notice == null ? PathNames.NormalizeCommandPath(path,allowDriveName:mute) : PathNames.NormalizeInventoryPath(path);
    private void BindReads() {
        dispatch.BindProgress<ItemSearch>(nameof(ItemSearch), Search);
        dispatch.BindProgress<FolderChanges>(nameof(FolderChanges), Changes);
        dispatch.BindProgress<ItemThumbnails>(nameof(ItemThumbnails), Thumbnails);
        dispatch.Bind<ItemList>("ItemList", ListItems);
        dispatch.Bind<Watch>(CommandKeys.HostWatch,async (p,ct) => new(ApiResult.Ok,await host.Watch(p,ct)));
        dispatch.BindProgress<ActivityRequest>(nameof(ActivityRequest),ReadActivity);
        dispatch.Bind<RunList>("RunList",async (p,ct) => { await Pair(p.Pair,ct); return await Page(host.RunReader.Runs(p,ct),ct); });
        dispatch.Bind<RunLines>("RunLines",async (p,ct) => { await Pair(p.Pair,ct); return await host.RunReader.Lines(p,ct); });
    }
    private async Task<ApiResult> Update(PairUpdate p,CancellationToken ct) {
        if (!p.ValidChange()) return new(ApiResult.Invalid);
        return await Mutate(() => Apply(p,ct),ct);
    }
    private async Task<ApiResult> Apply(PairUpdate p,CancellationToken ct) {
        var pair = await Pair(p.Id,ct);
        if (p.FixWindowsNames is {} fix) {
            bool? choice = fix switch { PairUpdate.AsApp => null, PairUpdate.On => true, PairUpdate.Off => false, _ => throw new ArgumentException(nameof(p.FixWindowsNames)) };
            PairRules? before = null, after = null;
            await host.Store!.Pairs.SetRulesAsync(p.Id,r => {
                before = r;
                return after = r with { FixWindowsNames = choice };
            },ct);
            var app = host.FixWindowsNames;
            if (before?.FixesNames(app) == false && after!.FixesNames(app)) host.Loop(pair.Id)?.Wake();
        }
        else if (p.Name != null || p.DropboxIcon.HasValue) {
            if (p.Name is {} name) {
                if (string.IsNullOrWhiteSpace(name)) return new(ApiResult.Invalid,Refusal:TextKey.PairNameRequired);
                await host.Store!.Pairs.SetNameAsync(p.Id,name,ct);
            } else await host.Store!.Pairs.SetDropboxIconAsync(p.Id,p.DropboxIcon!.Value,ct);
            var saved = await Pair(p.Id,ct);
            host.RefreshIcon(saved);
            return new(ApiResult.Ok,saved);
        } else if (p.NewFilesOnlineOnly is {} online) {
            await host.Rules(pair,r => r with { NewFilesOnlineOnly = online },ct);
        } else {
            if (IgnoreRule.PrepareEdit(pair.Rules.Ignores,p.OriginalIgnores,p.Ignores ?? [p.IgnoreRuleDelta!.Rule],out var edit,p.IgnoreRuleDelta?.Added) is {} error)
                return new(ApiResult.Refused,Refusal:error);
            await host.Rules(pair,r => r with { Ignores = edit(r.Ignores) },ct);
        }
        return new(ApiResult.Ok,await Pair(p.Id,ct));
    }
    private async Task<ApiResult> Exclude(SetExclusion p,CancellationToken ct) {
        IReadOnlyList<FolderStateOutcome>? committed = null;
        var result = await Mutate(async () => {
            var pair = await Pair(p.Id,ct); if(p.ExpectedRoots!=null && pair.Roots!=p.ExpectedRoots) return new(ApiResult.Stale); var rows = p.Rows ?? throw new ArgumentException(nameof(p.Rows)); string? next = null;
            if (p.GroupBy != null || p.Group != null || p.Search != null) {
                // A whole group is previewed from one page of its rows; a page with a Next means the group does not fit one step.
                if (!p.Preview || rows.Count != 0 || p.Group == null) throw new ArgumentException(nameof(p.Group));
                var listed = await Page(Items(pair,new(p.Id,ItemList.Notices,GroupBy:p.GroupBy,Group:p.Group,Search:p.Search),ct),ct);
                if (listed.Value is not Page<ItemInfo> page) return listed;
                rows = [.. page.Items.Select(i => new FolderStateChange(i.Path!,p.State,Notice:i.Code))]; next = page.Next;
            }
            var saved = await new FolderStatesSave(host).SaveFolders(pair,rows,p.Preview,ct,p.Siblings);
            if (!p.Preview) committed = saved.Rows;
            if (p.Group == null && rows.All(r => r.Notice == null)) return new(ApiResult.Ok,saved);
            // A notice Save replies without the rules: Preview with its outcome rows, Confirm with a count per outcome word.
            return new(ApiResult.Ok,p.Preview ? new Page<FolderStateOutcome>(saved.Rows,next) : NoticeActionResult.Of(saved.Rows.Select(FolderStatesSave.Word)));
        },ct);
        if (committed != null) foreach (var row in committed)
            LogFiles.Result(row.State, result.Value is NoticeActionResult ? FolderStatesSave.Word(row) : row.Outcome, row.Path, p.Id);
        return result;
    }
    private Task<ApiResult> Remove(RemovePair p,CancellationToken ct) => Mutate(async () => {
        var pair = await Pair(p.Id,ct);
        var result = await host.Remove(p.Id,p.Choice,ct);
        return new(result.Choices == null ? ApiResult.Ok : ApiResult.Choice,result,CommandText.Removed(result.Effect,pair.Name));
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
    private async Task<ApiResult> CancelRepair(PairId p,CancellationToken ct) {
        Task<bool>? settlement;
        await host.Gate.WaitAsync(ct);
        try {
            if (host.StartupState != HostInfo.Ready) return new(ApiResult.NotReady,Reason:host.Refusal);
            await Pair(p.Id,ct);
            settlement = host.Loop(p.Id)?.CancelRepair();
        } finally { host.Gate.Release(); }
        return new(settlement == null ? ApiResult.Stale : await settlement ? ApiResult.Ok : ApiResult.Failed);
    }
    private async Task<ApiResult> Repair(RepairPair p,Func<object?,Task> progress,CancellationToken ct) {
        Task<RunEvent?>? waiting = null;
        var acceptance = Task.CompletedTask;
        await host.Gate.WaitAsync(ct);
        try {
            if (host.StartupState != HostInfo.Ready) return new(ApiResult.NotReady,Reason:host.Refusal);
            var pair = await Pair(p.Id,ct);
            if (pair.LastError == nameof(TextKey.FailDriveRestored)) return new(ApiResult.Refused,Reason:Text.Get(TextKey.FailDriveRestored));
            if (!pair.Rules.Paused) await host.Launch(pair,ct,requested:true,onRunner:(log,loop) =>
                waiting = new LiveOutput().FollowAsync(log,() => { loop.RequestRepair(userOnly:true); return acceptance = loop.SaveRepairAsync(ct); },p.ShowFiles,e=>progress(e),host.Settings,log.Ended,ct));
            if (waiting == null) return new(ApiResult.Refused,Reason:(pair.Rules.Paused ? null : host.HoldReason) ?? Render.Reason(pair));
            try { await acceptance; }
            catch { await waiting; throw; }
        } finally { host.Gate.Release(); }
        var end = await waiting;
        if (end is { FullRepair: true, Detail: LogLine.Stopped }) return new(ApiResult.Cancelled,end);
        if (end is {} terminal) return new(terminal.SuccessfulRepairEnd ? ApiResult.Ok : ApiResult.Failed,terminal);
        await host.Gate.WaitAsync(ct);
        try {
            return host.Store?.Pairs.Find(p.Id) is { LastError: {} error } pair
                ? new(ApiResult.Refused,Reason:Render.Reason(pair,error)) : new(ApiResult.Failed,Reason:RepairPair.MemberEnded);
        } finally { host.Gate.Release(); }
    }
    private async Task<ApiResult> EmptyPrivateBin(EmptyBin request,CancellationToken ct)
    {
        if (host.LocalFiles.EmptyBin is not {} empty) return new(ApiResult.Unsupported);
        if (request.Preview) return new(ApiResult.Ok, await host.LocalFiles.BinSizeAsync(host.BinRoots, ct));
        return await Mutate(async () => {
            try {
                var entries = await empty(host.BinRoots, ct);
                if (host.Store is {} db) await db.PruneRecoveryAsync(entries, ct);
                return new(ApiResult.Ok);
            }
            // Some entries may already be gone. Never repeat the operation automatically.
            catch (Exception e) when (e is OperationCanceledException or ItemFailedException or InsufficientSpaceException || LocalErrors.IsFileFailure(e)) { return new(ApiResult.Unknown); }
        },ct);
    }
    private Task<PairDef> Pair(string id,CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(host.Store?.Pairs.Find(id) ?? throw new KeyNotFoundException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id)))); }
    private async Task<ApiResult> Mutate(Func<Task<ApiResult>> apply,CancellationToken ct) {
        await host.Gate.WaitAsync(ct);
        try { return host.StartupState == HostInfo.Ready ? await apply() : new(ApiResult.NotReady,Reason:host.Refusal); }
        finally { host.Gate.Release(); }
    }
    /// <summary>Answers one typed call in process, off the caller's thread, with the reply a pipe client gets: outputs reach progress as the pipe client
    /// sees them and, without progress, a paged listing's pages join its rows. A call cancelled before it starts throws and changes nothing.</summary>
    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default,Func<JsonElement,Task>? progress = null) => dispatch.Call(method,input,ct,progress);
    /// <summary>Answers one call frame; progress receives each output before the result.</summary>
    public Task<ApiResult> Call(byte[] frame,CancellationToken ct,Func<object?,Task>? progress = null) => dispatch.Call(frame,ct,progress);
}
