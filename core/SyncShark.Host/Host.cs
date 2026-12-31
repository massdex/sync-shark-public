using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Host.Presentation;
namespace SyncShark.Host;

/// <summary>Owns attached pair lifetimes, shared feeds and transitions.</summary>
// One type: the pairs, their running loops and the store are opened, changed and stopped under one owner and in one order.
public sealed partial class Host
{
    /// <summary>Opens the process log shared by the application, its services and provider callbacks.</summary>
    public static ILog OpenAppLog(string dataFolder, int bufferCharacters) => LogFiles.OpenApp(dataFolder, bufferCharacters);
    private readonly ILocalFiles local;
    private readonly Func<string, IObservedStore, ILocalObserver> observe;
    internal readonly HostProviders Providers;
    internal readonly HostDrives Drives;
    internal readonly RunReader RunReader;
    internal readonly BinSize Bin;
    /// <summary>Sends this device's activity to its accounts; null on a platform that does not send yet.</summary>
    internal ActivitySender? Sender { get; set; }
    internal ActivityIndex? Index { get; private set; }
    /// <summary>Uses the platform's local files and one change observer per volume root.</summary>
    public Host(Func<string, Task<(IRemoteReader, IRemoteWriter, IAccountFiles?)>> providerFor, ILocalFiles local,
        Func<string, IObservedStore, ILocalObserver> observe, EngineSettings? settings = null)
    {
        this.local = local;
        this.observe = observe;
        Settings = settings ?? SettingsParser.Load();
        Providers = new(providerFor);
        Drives = new(this);
        RunReader = new(this, files);
        Bin = new(ct => local.BinFoldersAsync(BinRoots, ct), (folder, ct) => Task.Run(() => local.BinSizeAsync(BinRoots, folder, ct), ct)); // A device may count on the thread that asks.
        local.BinMoved = Bin.Move;
        Changes = new(this);
        resumes = new(this);
        Bindings = new(this, Entry, () => !started);
    }
#if WINDOWS
    /// <summary>The Windows host: held-handle local files and one change-journal reader per volume.</summary>
    public Host(Func<string, Task<(IRemoteReader, IRemoteWriter, IAccountFiles?)>> providerFor)
        : this(providerFor, SettingsParser.Load()) { }
    private Host(Func<string, Task<(IRemoteReader, IRemoteWriter, IAccountFiles?)>> providerFor, EngineSettings settings)
        : this(providerFor, new LocalWrites(LogFiles.App), (root, store) => new VolumeFeed(root, store, new DiagnosticLog(),settings),settings) { }
#endif
    private sealed record Member(RunLog Log, CancellationTokenSource Stop, PairLoop Loop, Task Running);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Member> members = new();
    private readonly Dictionary<string, ILocalObserver> feeds = new(PathNames.Comparer);
    private readonly LogFiles files = new();
    internal readonly PairRoots Bindings;
    private volatile IReadOnlyList<PairDef> topology = [];
    /// <summary>The answer for a pair whose folder, account and Dropbox folder a pair here already joins; null for any other.</summary>
    internal ApiResult? Paired(PairDef pair) => topology.Any(pair.SameEndpoints) ? new(ApiResult.Conflict,Reason:ClientText.AlreadyPaired) : null;
    internal IEnumerable<string> BinRoots => topology.Select(p => p.LocalRoot);
    internal string StartupState => stopped ? HostInfo.Stopping : Refusal != null ? ApiResult.Refused : started ? HostInfo.Ready : HostInfo.Starting;
    internal readonly TimedResumes resumes;
    private volatile bool started, stopped;
    private readonly CancellationTokenSource stopping = new();
    private Task limiting = Task.CompletedTask;
    internal readonly SemaphoreSlim Gate = new(1);
    internal EngineSettings Settings { get; }
    internal Db? Store { get; private set; }
    internal string? Refusal { get; private set; }
    private string database = null!;
    internal string Logs { get; private set; } = null!;
    internal Action StopIntake { get; private set; } = null!;

    /// <summary>The app settings the store's settings file holds; the defaults while there is no store, none before the host has started.</summary>
    internal AppSettings? AppSettings => started ? Store?.AppSettings ?? new() : null;
    /// <summary>The name the system gives this device, from the platform that makes the host; null when it gives none.</summary>
    public string? SystemDeviceName { private get; init; }
    /// <summary>This device's name by one reading of <see cref="AppSettings"/>: the one the user chose, else the system's; none before the host has started.</summary>
    internal string? DeviceName(AppSettings? settings) => settings == null ? null : settings.DeviceName ?? SystemDeviceName;
    internal IDrivePreferences? DrivePreferences => Store;
    internal bool FixWindowsNames => Store?.FixWindowsNames == true;
    internal PairLoop? Loop(string id) => members.GetValueOrDefault(id)?.Loop;
    /// <summary>Attaches the store and its logs.</summary>
    public void Attach(Db? store, string? refusal, string databasePath, string logDirectory, Action stopIntake)
        => (Store, Refusal, database, Logs, StopIntake) = (store, refusal, databasePath, logDirectory, stopIntake);

    /// <summary>Opens the existing database in the app data folder, or records why it cannot be opened, then attaches it with that folder's logs.
    /// A settings file with no database yet opens the store too, so its app settings apply and a file that cannot be used refuses the start.</summary>
    public async Task AttachAsync(string dataFolder, Action stopIntake, CancellationToken ct)
    {
        var path = ResourceNames.DatabasePath(dataFolder);
        Attach(null, null, path, ResourceNames.LogDirectory(dataFolder), stopIntake);
        await OpenExisting(ct);
    }

    /// <summary>Why the host is waiting for storage before starting or releasing its runners.</summary>
    public string? StorageReason { get; private set; }
    /// <summary>Notifies a service without a live endpoint to read the current storage reason.</summary>
    public IProgress<string?>? StorageProgress { get; set; }
    private void WaitingForStorage(bool waiting)
    {
        if (waiting == (StorageReason != null)) return;
        StorageReason = waiting ? ClientText.StorageUnavailable : null;
        Changes.Changed();
        StorageProgress?.Report(StorageReason);
    }

    private async Task<bool> OpenExisting(CancellationToken ct)
    {
        try { Store = await Db.OpenExistingAsync(database, local, ct, new DiagnosticLog()); }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            var reason = LogFiles.Report(nameof(AttachAsync), e);
            if (Db.CanRetryStartup(e)) { WaitingForStorage(true); return false; }
            Refusal = reason;
        }
        return true;
    }

    internal Task<IReadOnlyList<PairDef>> List(CancellationToken ct) => Store?.Pairs.ListAsync(ct) ?? Task.FromResult<IReadOnlyList<PairDef>>([]);
    /// <summary>Starts the pairs after their complete list is available.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        if (!await StartRunners(release: false, ct)) return;
        Index?.Start(Logs,topology);
        _ = Bin.Read(recount: false);
#if WINDOWS
        await Drives.RestoreDrives(ct);
#endif
        DownloadNote.Clear(ResourceNames.DownloadNotes(database), LogFiles.App);
    }

    // Only the unfinished read can repeat. Launch and the other effects consume one complete list under the same gate.
    private async Task<bool> StartRunners(bool release, CancellationToken ct)
    {
        var retries = new RetryWait();
        try {
            while (true) {
                await retries.WaitAsync(Settings.Backoff.RetryDelay, Settings.Clock, ct);
                await Gate.WaitAsync(ct);
                try {
                    if (stopped || (release ? heldRunners == null : started)) return false;
                    if (!release && Store == null && StorageReason != null && !await OpenExisting(ct)) {
                        retries.Failed();
                        continue;
                    }
                    if (Refusal != null) {
                        LogFiles.Result(nameof(StartAsync), ApiResult.Refused);
                        return false;
                    }
                    IReadOnlyList<PairDef> pairs;
                    try { pairs = await List(ct); }
                    catch (Exception e) when (Db.CanRetryStartup(e)) {
                        LogFiles.Result(nameof(List), RunLog.FailureTag(e));
                        WaitingForStorage(true);
                        retries.Failed();
                        continue;
                    }
                    ct.ThrowIfCancellationRequested();
                    WaitingForStorage(false);
                    if (release) await ReleaseLocked(pairs, ct);
                    else await StartLocked(pairs, ct);
                    return true;
                } finally { Gate.Release(); }
            }
        } finally { WaitingForStorage(false); }
    }

    private async Task StartLocked(IReadOnlyList<PairDef> pairs, CancellationToken ct)
    {
        LogRetention.Prune(Logs, TimeSpan.FromDays(Settings.LogRetentionDays), Settings.Clock.GetUtcNow(),
            e => new DiagnosticLog().Line(RunLog.FailureTag(e)), LogFiles.App);
        SetTopology(pairs);
        foreach (var pair in pairs) {
            await LaunchOrSwitchOff(pair, () => Launch(pair, ct));
            resumes.Schedule(pair);
        }
        Index=new(files,Settings);
        started = true;
        await AttendSender();
        Changes.Changed();
        LogFiles.Result(nameof(StartAsync), HostInfo.Ready);
        await EndRemovedLinks(ct);
        try
        {
            var entries = await local.TrimBinAsync(BinRoots, Settings.Clock, AppSettings!.TrimDays(Settings), ct);
            if (Store != null) await Store.PruneRecoveryAsync(entries.Contains, ct);
        }
        catch (Exception error) when (error is ItemFailedException or InsufficientSpaceException || LocalErrors.IsFileFailure(error)) { LogFiles.Result(nameof(ILocalFiles.TrimBinAsync), error.Message); }
        if (AppSettings!.BinLimit(Settings) is {} limit) limiting = LimitBin(limit);
    }
    // Nothing waits for this but a stop, which ends it: it can read much of the bins.
    private async Task LimitBin(long bytes)
    {
        try
        {
            var gone = await local.LimitBinAsync(BinRoots, bytes, stopping.Token);
            if (gone.Count == 0) return;
            // Only these records go: a pair that works meanwhile adds others.
            if (Store != null) await Store.PruneRecoveryAsync(entry => !gone.Contains(entry), stopping.Token);
            // A count that ran beside the deletions can take them off twice, so a new one follows it.
            await Task.WhenAny(Bin.Read(recount: false));
            _ = Bin.Read(recount: true);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception e) when (e is not OutOfMemoryException) { LogFiles.Result(nameof(ILocalFiles.LimitBinAsync), RunLog.FailureTag(e)); }
    }
    // A removal that was stopped leaves its folder linked in Windows. Only its own row tells that a link was ours, and none is ended at, in or around a saved pair's folder. What fails is told in the log alone and waits for the next start.
    private async Task EndRemovedLinks(CancellationToken ct)
    {
        await Logged("", async () => {
            foreach (var removed in Store?.Pairs.RemovedLinks() ?? [])
                await Logged(removed.Id, async () => {
                    if (PairRoots.BoundIfAvailable(removed)) {
                        if (!MayRegister(removed, SyncRoot.Paths([.. topology, removed]))) return;
                        new SyncRoot(removed, new DiagnosticLog()).Unregister();
                    }
                    await Store!.Pairs.RemovedLinkEndedAsync(removed.Id, ct);
                });
        });
    }
    private static async Task Logged(string pair, Func<Task> work) {
        try { await work(); }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { LogFiles.Result(nameof(EndRemovedLinks), RunLog.FailureTag(e), detail: pair); }
    }
    internal Action<IReadOnlyList<PairDef>> PublishTopology { private get; init; } =
#if WINDOWS
        ExplorerIntegration.Publish;
#else
        _ => { }; // Explorer integration exists only on Windows.
#endif
    private void SetTopology(IReadOnlyList<PairDef> pairs)
    {
        topology = pairs;
        try { PublishTopology(pairs); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { new DiagnosticLog().Line(RunLog.FailureTag(e)); }
    }

    internal Func<string,Dictionary<string,string>,bool> EligibleRoot { private get; init; } = SyncRoot.Eligible;

    // A Google Drive pair has no online-only files, so its folder is never registered; it still counts as a folder that another pair can overlap.
    private bool MayRegister(PairDef pair, Dictionary<string,string> paths) => pair.Provider != PairDef.GoogleDrive && EligibleRoot(pair.Id, paths);

    private PairLoop Entry(PairDef pair) => HostPairFactory.Entry(this, pair, feeds, observe, Bindings.GetOrCreate,
        () => MayRegister(pair, SyncRoot.Paths(topology)), () => Changes.Publish(true,false));
    internal static async Task<(RootIds Roots, DriveType? Type)> ReadRootsAsync(ILocalFiles files, string path, string remoteRoot, IRemoteReader reader, CancellationToken ct)
    {
        var (volume, file, type) = files.RootIdentity(path);
        var remote = await reader.RootIdAsync(remoteRoot, ct);
        return (new(volume, file, remote.FolderId, remote.NamespaceId), type);
    }
    // The store is made at the first save that needs one: a pair add or an app setting.
    internal async Task<Db> OpenStore(CancellationToken ct)
    {
        if (Store == null) {
            Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            Store = await Db.OpenAsync(database, local, ct, new DiagnosticLog());
        }
        return Store;
    }
    internal async Task Add(PairDef pair, CancellationToken ct, bool download = false)
    {
        var store = await OpenStore(ct);
        await Change(await List(ct), pair, false, false, ids => store.Pairs.AddAsync(pair, ct, ids), ct, requireChoice: !download);
        ActionStage(pair, TextKey.StagePairAdded);
        resumes.Schedule(pair);
    }
    internal async Task DetachAccount(IReadOnlyList<PairDef> pairs, string connectionId)
    {
        await Task.WhenAll(pairs.Where(p => p.ConnectionId == connectionId).Select(p => Cancel(p.Id)));
        foreach (var p in pairs.Where(p => p.ConnectionId == connectionId)) {
            heldRunners?.Remove(p.Id);
            Bindings.Remove(p.Id);
        }
    }
    internal async Task<SyncShark.Cli.Shared.Api.Removal> Remove(string id, string? choice, CancellationToken ct)
    {
        if (choice == OptionKeys.CancelValue) return new(ApiResult.Cancelled);
        if (choice is not (null or OptionKeys.DownloadValue or OptionKeys.NowValue)) throw new ArgumentException(nameof(choice));
        var before = await List(ct);
        var pair = before.Single(p => p.Id == id);
        if (choice == null && PairRoots.BoundIfAvailable(pair)) return new(SyncShark.Cli.Shared.Api.Removal.NeedsChoice,[OptionKeys.DownloadValue,OptionKeys.NowValue,OptionKeys.CancelValue]);
        await Change(before, pair, true, true, ids => Store!.Pairs.RemoveAsync(id, ct, ids), ct, now: choice == OptionKeys.NowValue, requireChoice: choice == null);
        await Sweep(pair, CancellationToken.None);
        resumes.Cancel(id);
        RunReader.Evict(id);
        return new(SyncShark.Cli.Shared.Api.Removal.Removed);
    }
    internal Task<PairDef> Pair(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Store?.Pairs.Find(id) ?? throw new KeyNotFoundException(Text.Get(TextKey.PairUnknown,(TextArg.Pair,id))));
    }
    /// <summary>Runs one change under the gate, or answers that the host is not ready.</summary>
    internal async Task<ApiResult> Mutate(Func<Task<ApiResult>> apply, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try {
            // Also after a change that failed halfway: a pair, an account or this device's name can be another one now.
            try { return StartupState == HostInfo.Ready ? await apply() : new(ApiResult.NotReady, Reason: Refusal); }
            finally { await AttendSender(); }
        }
        finally { Gate.Release(); }
    }
    internal ILocalFiles LocalFiles => local;
    // The device's stored form of a local path, or null when its name rule refuses it.
    internal string? LocalName(string path)
    {
        try { return local.LocalPath(path); }
        catch (ArgumentException) { return null; }
    }
    internal async Task<IRemoteReader> RootReader(PairDef pair,CancellationToken ct) => (await Providers.ProviderAsync(pair,ct)).Reader;
    internal async Task<(RootIds Roots, DriveType? Type)> ReadRoots(PairDef pair,CancellationToken ct) =>
        await ReadRootsAsync(local,pair.LocalRoot,pair.RemoteRoot,await RootReader(pair,ct),ct);
    internal async Task Root(PairDef pair, FirstSyncRange? first, (RootIds Roots, DriveType? Type) sample, CancellationToken ct, bool download = false)
    {
        var (ids, type) = sample;
        var updated = pair with { Roots = ids, LastError = null, LocalDriveType = pair.Roots == ids ? pair.LocalDriveType : type };
        await Change(await List(ct), updated, false, first != null || pair.Roots != ids, invalidate => Store!.Pairs.AcceptRootsAsync(updated, ids, first, ct, invalidate), ct, requireChoice: !download);
    }

    // The pairs after a change, those it stops, and which of these it takes the online-only files from.
    private (List<PairDef> After, PairDef[] Stopped, Func<IEnumerable<PairDef>> Bound) Affected(IReadOnlyList<PairDef> before, PairDef target, bool remove, bool reset)
    {
        var after = before.Where(p => p.Id != target.Id).ToList();
        if (!remove) after.Add(target);
        var prior = SyncRoot.Paths(before);
        var next = SyncRoot.Paths(after);
        var stopped = before.Where(p => p.Id == target.Id || MayRegister(p, prior) != MayRegister(p, next)).ToArray();
        return (after, stopped, () => stopped.Where(p => (p.Id == target.Id && reset || !MayRegister(p, next)) &&
            (remove ? PairRoots.BoundIfAvailable(p) : SyncRoot.Binding(p) == true)));
    }
#if WINDOWS
    /// <summary>The loop that reads and fetches the pair's files, also while the pair is paused.</summary>
    internal async Task<PairLoop> LoopFor(PairDef pair, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { return Loop(pair.Id) ?? Bindings.For(pair).Entry; }
        finally { Gate.Release(); }
    }
#endif
    /// <summary>Downloads the online-only files a change is about to need, while the pairs go on and without the gate, so that Pause, Cancel and
    /// the other pairs' commands go on too. The change itself finds them on this device; it proves that and refuses what is missing.
    /// Until the user has <paramref name="agreed"/> it downloads nothing: the answer is the question to ask, or null when there is no such file or a pair could not be counted.</summary>
    internal async Task<ApiResult?> Download(PairDef target, bool remove, bool reset, bool agreed, CancellationToken ct)
    {
#if WINDOWS
        (PairDef Pair, PairLoop Entry)[] bound = [];
        await Mutate(async () => {
            var roots = Affected(await List(ct), target, remove, reset).Bound().Select(p => (Pair: p, Root: Bindings.For(p))).ToArray();
            if (agreed) foreach (var (_, root) in roots) root.Connect();
            bound = [.. roots.Select(item => (item.Pair, item.Root.Entry))];
            return new(ApiResult.Ok);
        }, ct);
        var asked = new List<(string Pair, long Files, long Bytes)>();
        foreach (var (pair, entry) in bound)
            try {
                var (files, bytes) = await entry.MaterializeAsync(ct, download: agreed);
                if (files != 0) asked.Add((pair.Name, files, bytes));
            }
            // The change walks this pair again and refuses if it cannot be completed; a question without this pair could leave out a part of the download.
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { new DiagnosticLog().Line(RunLog.FailureTag(e)); if (!agreed) return null; }
        return asked.Count == 0 ? null : new(ApiResult.Choice, Reason: ClientText.DownloadQuestion(asked));
#else
        await Task.CompletedTask; // Online-only files exist only on Windows.
        return null;
#endif
    }

    // Drain the old sessions first; keep every registration until every required physical walk has succeeded.
    private async Task Change(IReadOnlyList<PairDef> before, PairDef target, bool remove, bool reset,
        Func<IEnumerable<string>, Task> commit, CancellationToken ct, bool now = false, bool requireChoice = false)
    {
        var (after, affected, bound) = Affected(before, target, remove, reset);
        var restart = affected.Where(p => LiveMember(p.Id) != null).Select(p => p.Id).ToHashSet();
        bool committed = false;
        try {
            await Task.WhenAll(affected.Select(p => Cancel(p.Id)));
            var owned = bound().Select(p => (p.Id, p.LocalRoot, Root: Bindings.For(p))).ToArray();
            bool removesOwnedLink = remove && owned.Any(p => p.Id == target.Id);
            if (requireChoice && removesOwnedLink) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyRemoveChoices));
            foreach (var (id, folder, root) in owned) {
                if (now && id == target.Id) continue;
                root.Connect();
#if WINDOWS
                long left;
                try { (left, _) = await root.Entry.MaterializeAsync(ct, download: !requireChoice); }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
                    throw new ItemFailedException(folder, TextKey.DownloadIncomplete, e);
                }
                // An online-only file that the user was not asked about, such as one freed since: trying again asks.
                if (left != 0) throw new InvalidDataException(Text.Get(TextKey.PairChangedDuringRequest));
#endif
            }
            if (!remove && (await ReadRoots(target,ct)).Roots != target.Roots) throw new InvalidDataException(Text.Get(TextKey.PairChangedDuringRequest));
            await commit(owned.Select(item => item.Id));
            committed = true;
            SetTopology(after);
            foreach (var (_, _, root) in owned) root.Unregister();
            if (removesOwnedLink) await Logged(target.Id, () => Store!.Pairs.RemovedLinkEndedAsync(target.Id, CancellationToken.None));
            if (remove || reset) Bindings.Remove(target.Id);
            // An unpaused pair always has a loop: Launch skips a paused one, and a moved pair may have had none (its account was disconnected).
            if (!remove) restart.Add(target.Id);
        } finally {
            foreach (var p in (committed ? (IEnumerable<PairDef>)after : before).Where(p => restart.Contains(p.Id)))
                await LaunchOrSwitchOff(p, () => Launch(p, CancellationToken.None));
        }
    }
    /// <summary>Makes an item due after something else was done for it, and wakes a running pair. It scans nothing; a press on Retry goes to <see cref="PressRetry"/>.</summary>
    internal async Task Retry(string id, string rel, CancellationToken ct)
    {
        if ((await Store!.Pairs.RetryAsync(id, rel, ct)).Found) Loop(id)?.Signal();
    }
    /// <summary>The user pressed Retry: makes the rows due that <paramref name="write"/> names, then has the pair's loop scan those that are unread. Where a
    /// Repair would be refused so is this, and nothing is written. A Google Drive pair is scanned whole instead, before any of these rows is acted on.</summary>
    internal async Task<ApiResult?> PressRetry(PairDef pair, Func<Task<IReadOnlyList<(bool Found, ItemRow? Unread)>>> write, CancellationToken ct)
    {
        PairLoop? running = null;
        var whole = pair.Provider == PairDef.GoogleDrive;
        if (await RunFor(pair, (_, loop) => {
            running = loop;
            if (whole) loop.RequestRepair(); // Before the rows are due: a turn that reads them sees this too.
        }, ct) is {} refused) return refused;
        var rows = await write();
        if (rows.Any(row => row.Found)) running!.Retry(whole ? [] : rows.Select(row => row.Unread).OfType<ItemRow>());
        return null;
    }
    /// <summary>Gives the pair's loop for what the user asked for by hand, starting a pair that has stopped with a problem. The answer is why it was refused: the pair
    /// is off, waits for the network or has a restored drive.</summary>
    internal async Task<ApiResult?> RunFor(PairDef pair, Action<RunLog,PairLoop> onRunner, CancellationToken ct)
    {
        if (pair.LastError == nameof(TextKey.FailDriveRestored)) return new(ApiResult.Refused,Reason:Text.Get(TextKey.FailDriveRestored));
        var ran = false;
        if (!pair.Rules.Paused) await Launch(pair,ct,requested:true,onRunner:(log,loop) => {
            ran = true;
            onRunner(log,loop);
        });
        return ran ? null : new(ApiResult.Refused,Reason:(pair.Rules.Paused ? null : HoldReason) ?? Render.Reason(pair));
    }
    internal string ShutdownReason = RunHistory.ServiceStopped;
    public async Task StopAsync(CancellationToken ct)
    {
#if WINDOWS
        await Drives.EndDrives();
#endif
        Task? indexing=null;
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            stopped = true;
            Changes.Changed();
            indexing=Index?.Stop();
            resumes.CancelAll();
            await stopping.CancelAsync();
            await Bin.Stop();
            try {
                try { await AttendSender(); }
                finally { await Task.WhenAll(members.Keys.ToArray().Select(id => Cancel(id, ShutdownReason))); }
            }
            finally {
                try {
                    Bindings.DisconnectAll();
                    await Task.WhenAll(feeds.Values.Select(f => f.DisposeAsync().AsTask()));
                }
                finally {
                    await limiting; // It writes to the store.
                    if (Store != null) await Store.DisposeAsync();
                    Store = null;
                }
            }
            LogFiles.Result(nameof(StopAsync), ShutdownReason);
        } finally {
            Gate.Release();
            if(indexing!=null) await indexing;
        }
    }
    private Task Sweep(PairDef pair, CancellationToken ct) => StageSweep.RecycleAsync(local, pair, ct, LogFiles.App); // StageSweep stays in Host.cs (layout rule)
}
