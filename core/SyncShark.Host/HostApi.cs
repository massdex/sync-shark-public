using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;

namespace SyncShark.Host;

/// <summary>Binds the catalog to the handlers the current host actually serves.</summary>
public sealed partial class HostApi
{
    private readonly HostDispatch dispatch;
    internal string instance => dispatch.instance;
    private readonly Host host;
    private readonly Commands commands;
    private readonly PairReads pairs;
    /// <summary>Serves the host's operations; a pipe server or an app in the same process calls it.</summary>
    // One table: one binding for each operation of the catalog, so its length is the number of operations.
    public HostApi(Host host, Commands commands)
    {
        this.host = host;
        this.commands = commands;
        dispatch = new(host);
        pairs = new(host);
        var notices = new NoticeLists(host,instance);
        var changes = new PairChanges(host,notices);
        var repairs = new PairRepairs(host);
        dispatch.Bind<PageFrom>(HostDispatch.PairList, (p,ct) => ReplyPage.Fill(pairs.Pairs(p,ct),ct));
        dispatch.Bind<ItemList>(nameof(ItemList), notices.List);
        var browser = new AccountBrowser(host,commands);
        BindReads(browser);
        BindFiles(browser);
        BindBackup();
        BindDevices(browser);
        dispatch.Bind<Empty>(HostDispatch.HostGet, (_,_) => {
            var generation = host.Changes.Generation;
            var settings = host.AppSettings;
            return Task.FromResult(new ApiResult(ApiResult.Ok, new HostInfo(instance, ApiWire.Version, dispatch.Methods, host.StartupState, host.Refusal ?? host.StorageReason,generation,settings,host.DeviceName(settings))));
        });
        dispatch.Bind<EmptyBin>(CommandKeys.BinEmpty, EmptyPrivateBin);
        dispatch.Bind<Empty>(CommandKeys.HostStop, (_,_) => {
            host.StopIntake();
            return Task.FromResult(new ApiResult(ApiResult.Ok));
        });
        dispatch.Bind<PairId>(HostDispatch.PairGet, async (p,ct) => new(ApiResult.Ok, await pairs.Info(await host.Pair(p.Id,ct),p.DefinitionOnly,ct)));
        dispatch.Bind<SetPaused>(HostDispatch.PairSetPaused, (p,ct) => host.Mutate(async () => {
            await host.Pause(p.Id == null ? null : await host.Pair(p.Id,ct),p.Paused,ct,p.ResumeAt);
            return new(ApiResult.Ok);
        },ct));
        dispatch.Bind<PairUpdate>(nameof(PairUpdate), changes.Update);
        dispatch.Bind<SetExclusion>(HostDispatch.PairSetExclusion, changes.Exclude);
        dispatch.Bind<AcceptRoots>(HostDispatch.PairAcceptRoots, changes.Roots);
        dispatch.BindProgress<ItemPath>(HostDispatch.ItemRetry, (p,_,ct) => host.Mutate(async () => {
            var pair = await host.Pair(p.Pair,ct);
            var (path, found) = (NoticePath(p.Path,p.Notice), false);
            return await host.PressRetry(pair,async () => {
                var row = await host.Store!.Pairs.RetryAsync(p.Pair,path,ct,p.Notice);
                found = row.Found;
                return [row];
            },ct) ?? new(found ? ApiResult.Ok : ApiResult.Absent);
        },ct),
            noticeBatch: (method,p,ct) => notices.ApplyBatch(method, p, retry: true, ct));
        dispatch.BindProgress<SetIgnored>(HostDispatch.ItemSetIgnored, (p,_,ct) => host.Mutate(async () => {
            await host.Pair(p.Pair,ct);
            return new(await host.Store!.Pairs.IgnoreAsync(p.Pair,NoticePath(p.Path,p.Notice,p.Mute),ct,p.Ignored,p.Notice,p.Mute) ? ApiResult.Ok : ApiResult.Absent);
        },ct),
            noticeBatch: (method,p,ct) => notices.ApplyBatch(method, p, retry: false, ct));
        dispatch.Bind<Pin>(HostDispatch.ItemPin, (p,ct) => host.Mutate(async () => {
            host.Bindings.Pin(await host.Pair(p.Pair,ct),PathNames.NormalizeCommandPath(p.Path),p.Pinned);
            return new(ApiResult.Ok);
        },ct));
        dispatch.Bind<DeleteRefusedVersion>(HostDispatch.ItemDeleteRefusedVersion, changes.Delete);
        dispatch.Bind<ItemPath>(HostDispatch.ItemUseThisVersion, changes.UseThisVersion);
        dispatch.Bind<ItemPath>(HostDispatch.ItemChooseDevice, (p,ct) => changes.ChooseVersion(p,Side.Local,ct));
        dispatch.Bind<ItemPath>(HostDispatch.ItemChooseDropbox, (p,ct) => changes.ChooseVersion(p,Side.Remote,ct));
        dispatch.Bind<ItemRename>(nameof(ItemRename), new NoticeRenames(host,notices).Rename);
        dispatch.Bind<HostSettings>(HostDispatch.HostSetSettings, (p, ct) => SetAppSettings(p, ct));
        dispatch.Bind<AccountList>(nameof(AccountList),(p,ct) => commands.Accounts(ct,p.Id,host.Providers.DrivesFor != null));
        dispatch.Bind<ConnectAccount>(HostDispatch.AccountConnect, Connect);
        dispatch.Bind<AccountId>(HostDispatch.AccountDisconnect,async (p,ct) => {
            try { return await commands.Disconnect(host,p,ct); }
            // Also when the call ends early: the account can be gone by then.
            finally { if (!Connections.IsGoogle(p.Id)) await devices.ForgetAsync(p.Id); }
        });
        dispatch.Bind<RemovePair>(HostDispatch.PairRemove, changes.Remove);
        dispatch.Bind<AddPair>(HostDispatch.PairAdd,(p,ct) => PairEndpoints.Add(host,p,ct));
        dispatch.BindProgress<RepairPair>(HostDispatch.PairRepair,repairs.Run);
        dispatch.Bind<PairId>(HostDispatch.PairCancelRepair,repairs.Cancel);
        dispatch.CheckCatalog();
    }
    private Task<ApiResult> SetAppSettings(HostSettings p, CancellationToken ct, IReadOnlyList<IgnoreRule>? restored = null) => host.Mutate(async () => {
        if (p.RecycleBinTrimDays is < 1) throw new ArgumentException(nameof(p.RecycleBinTrimDays));
        if (p.RecycleBinMaxGigabytes is < 0) throw new ArgumentException(nameof(p.RecycleBinMaxGigabytes));
        if (p.DeviceName is {} name && string.IsNullOrWhiteSpace(name)) return new(ApiResult.Invalid,Refusal:TextKey.DeviceNameRequired);
        if (p.OriginalIgnores != null && p.Ignores == null || p.Ignores?.Any(r => r?.Value == null) == true || p.OriginalIgnores?.Any(r => r?.Value == null) == true)
            return new(ApiResult.Invalid, Refusal: TextKey.InvalidIgnoreValue);
        var current = host.AppSettings!;
        var ignores = current.Ignores;
        if (p.Ignores != null && IgnoreRule.Edit(current.Ignores, p.OriginalIgnores, p.Ignores, out ignores) is { } error)
            return new(ApiResult.Refused, Refusal: error);
        if (restored != null && !host.BinRoots.Any() && !current.Ignores.SequenceEqual(restored)) ignores = restored;
        var store = await host.OpenStore(ct);
        var fixNames = p.FixWindowsNames ?? current.FixWindowsNames;
        var turnedOn = !current.FixWindowsNames && fixNames
            ? (await host.List(ct)).Where(pair => pair.Rules.FixWindowsNames == null).Select(pair => pair.Id).ToArray() : [];
        await store.SetAppSettingsAsync(fixNames, p.Theme, p.StatusIcons, p.RecycleBinTrimDays, ct, turnedOn, p.MobileData, p.PinFilesHeader, p.MagicCapsule, p.DeviceName, ignores, host.SetIgnores, p.RecycleBinMaxGigabytes);
        foreach (var id in turnedOn) host.Loop(id)?.Wake();
        return new(ApiResult.Ok, store.AppSettings);
    },ct);

    // A notice action names its row by the stored inventory path, which a command path may refuse (a top-level drive-like name).
    internal static string NoticePath(string path,string? notice,bool mute = false) => notice == null ? PathNames.NormalizeCommandPath(path,allowDriveName:mute) : PathNames.NormalizeInventoryPath(path);
    private void BindReads(AccountBrowser browser)
    {
        dispatch.BindProgress<ItemSearch>(nameof(ItemSearch), browser.Search);
        dispatch.BindProgress<FolderChanges>(nameof(FolderChanges), browser.Changes);
        dispatch.BindProgress<ItemThumbnails>(nameof(ItemThumbnails), browser.Thumbnails);
        dispatch.Bind<Watch>(CommandKeys.HostWatch,async (p,ct) => new(ApiResult.Ok,await host.Changes.Watch(p,ct)));
        // Another device's logs are never answered with those of this one: a pair or a log can have the same ID on both.
        dispatch.Bind<RunList>(nameof(RunList),async (p,ct) => {
            if (p.Account != null || p.Device != null) return await devices.Runs(p,ct);
            await host.Pair(p.Pair,ct);
            return await ReplyPage.Fill(host.RunReader.Runs(p,ct),ct);
        });
        dispatch.Bind<RunLines>(nameof(RunLines),async (p,ct) => {
            if (p.Account != null || p.Device != null) return await devices.Lines(p,ct);
            await host.Pair(p.Pair,ct);
            return await host.RunReader.Lines(p,ct);
        });
    }
    private void BindFiles(AccountBrowser browser)
    {
        var folders = new FolderEdits(host,browser);
        var files = new AccountFileActions(host,browser);
        var listing = new FolderListing(host,browser);
        dispatch.BindProgress<FolderChildren>(nameof(FolderChildren), (p,send,ct) => listing.Children(commands,p,send,ct));
        dispatch.BindProgress<CreateFolder>(nameof(CreateFolder),(p,_,ct) => folders.Create(p,ct),body => folders.CreateLocal(ApiWire.Input<CreateLocalFolder>(body)));
        dispatch.BindProgress<ItemMove>(nameof(ItemMove), files.Move,body => folders.RenameLocal(ApiWire.Input<RenameLocalFolder>(body)));
        dispatch.BindProgress<ItemDelete>(nameof(ItemDelete), files.Delete);
        dispatch.BindProgress<ItemLink>(nameof(ItemLink), files.Link);
        dispatch.BindProgress<ItemUpload>(nameof(ItemUpload), files.Upload);
        dispatch.BindProgress<ItemDownload>(nameof(ItemDownload), files.Download);
        dispatch.BindProgress<ItemRestore>(nameof(ItemRestore), files.Restore);
        dispatch.BindProgress<ItemPreview>(nameof(ItemPreview), files.Preview);
        dispatch.Bind<ItemRevisions>(nameof(ItemRevisions), files.Revisions);
        dispatch.Bind<ItemStat>(nameof(ItemStat), files.Stat);
        dispatch.Bind<DropboxRoutes>(nameof(DropboxRoutes),(p,_) => Task.FromResult(DropboxRouteCalls.List(p)));
        dispatch.Bind<DropboxCall>(nameof(DropboxCall),(p,ct) => DropboxRouteCalls.Call(files,p,ct));
        dispatch.Bind<Empty>(nameof(DriveList),DriveList);
        dispatch.Bind<DriveSet>(nameof(DriveSet),(p,ct) => SetDrive(p.Account,p.Preference,ct));
        dispatch.Bind<Empty>(nameof(FailedSaves),FailedSaves);
    }
    private Task<ApiResult> Connect(ConnectAccount request, CancellationToken ct) => request switch
    {
        (null or "" or OptionKeys.DropboxValue, null, null) => commands.Connect(host, ct),
        (Connections.GoogleService, var file, var id) when (file == null ? Connections.IsGoogle(id) : id == null && ClientPath(file))
#if WINDOWS
            => commands.Google.Connect(commands, host, file, id, ct),
#else
            => Task.FromResult(new ApiResult(ApiResult.Unsupported)),
#endif
        _ => Task.FromResult(new ApiResult(ApiResult.Invalid))
    };

    // Validate the request without opening the file. Only the Windows sign-in reads it.
    private static bool ClientPath(string file) =>
#if WINDOWS
        Path.IsPathFullyQualified(file) && char.IsAsciiLetter(file[0]) &&
        file[Path.GetPathRoot(file)!.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar])
            .All(WindowsNames.IsWindowsName);
#else
        !string.IsNullOrWhiteSpace(file);
#endif

    private async Task<ApiResult> EmptyPrivateBin(EmptyBin request,CancellationToken ct)
    {
        if (host.LocalFiles.EmptyBin is not {} empty) return new(ApiResult.Unsupported);
        if (request.Preview)
        {
            var (found, counted) = await host.Bin.Read(request.Recount, request.Folder).WaitAsync(ct);
            PrivateBinSize[] bins = [.. found.Select(bin => host.LocalFiles.ShownBin(bin.Folder) is var shown && shown != bin.Folder ? bin with { Shown = shown } : bin)];
            try { await counted; }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { return HostDispatch.Failed(e) with { Value = bins }; }
            return new(ApiResult.Ok, bins);
        }
        if (request.Recount) return new(ApiResult.Invalid);
        // Listed before the gate: a version that reaches a bin after that bin was listed stays.
        var listed = await empty(host.BinRoots, request.Folder, null, ct);
        return await host.Mutate(async () => {
            string? folder = null;
            if (request.Folder != null)
            {
                // Only compared: what is emptied is the folder that this host found itself.
                folder = (await host.LocalFiles.BinFoldersAsync(host.BinRoots, ct)).FirstOrDefault(bin => bin.Equals(request.Folder, StringComparison.OrdinalIgnoreCase) && (request.Shown == null || host.LocalFiles.ShownBin(bin).Equals(request.Shown, StringComparison.OrdinalIgnoreCase)));
                if (folder == null) return new(ApiResult.Absent);
            }
            try {
                var removed = await empty(host.BinRoots, folder, listed, ct);
                if (host.Store is {} db)
                    try { await db.PruneRecoveryAsync(entry => !removed.Contains(entry), ct); }
                    // The files are gone. A record that stays only names a copy that is not found.
                    catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { LogFiles.Report(nameof(Db.PruneRecoveryAsync), e); }
                return new(ApiResult.Ok);
            }
            catch (ItemFailedException) { return new(ApiResult.Failed, Reason: ClientText.Get(ClientKey.SyncSharkDidNotComplete)); }
            // Some entries may already be gone. Never repeat the operation automatically.
            catch (Exception e) when (e is OperationCanceledException or InsufficientSpaceException || LocalErrors.IsFileFailure(e)) { return new(ApiResult.Unknown); }
            finally { _ = host.Bin.Read(recount: true, folder); }
        },ct);
    }
    /// <summary>Answers one typed call in process, off the caller's thread, with the reply a pipe client gets: outputs reach progress as the pipe client
    /// sees them and, without progress, a paged listing's pages join its rows. A call cancelled before it starts throws and changes nothing.</summary>
    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default,Func<JsonElement,Task>? progress = null) => dispatch.Call(method,input,ct,progress);
    /// <summary>Answers one call frame; progress receives each output before the result.</summary>
    public Task<ApiResult> Call(byte[] frame,CancellationToken ct,Func<object?,Task>? progress = null) => dispatch.Call(frame,ct,progress);
}
