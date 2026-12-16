using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
namespace SyncShark.Host;

/// <summary>Owns attached pair lifetimes, shared feeds and transitions.</summary>
public sealed partial class Host
{
    /// <summary>Opens the process log shared by the application, its services and provider callbacks.</summary>
    public static ILog OpenAppLog(string dataFolder, int bufferCharacters) => LogFiles.OpenApp(dataFolder, bufferCharacters);
    private readonly ILocalFiles local;
    private readonly Func<string, IObservedStore, ILocalObserver> observe;
    internal readonly HostProviders Providers;
    internal readonly HostNames Names;
    internal readonly HostDrives Drives;
    internal readonly RunReader RunReader;
    /// <summary>Uses the platform's local files and one change observer per volume root.</summary>
    public Host(Func<string, (IRemoteReader, IRemoteWriter, IAccountFiles?)> providerFor, ILocalFiles local,
        Func<string, IObservedStore, ILocalObserver> observe, EngineSettings? settings = null)
    {
        this.local = local; this.observe = observe; Settings = settings ?? SettingsParser.Load();
        Providers = new(providerFor); Names = new(this); Drives = new(this); RunReader = new(this, files);
    }
#if WINDOWS
    /// <summary>The Windows host: held-handle local files and one change-journal reader per volume.</summary>
    public Host(Func<string, (IRemoteReader, IRemoteWriter, IAccountFiles?)> providerFor)
        : this(providerFor, SettingsParser.Load()) { }
    private Host(Func<string, (IRemoteReader, IRemoteWriter, IAccountFiles?)> providerFor, EngineSettings settings)
        : this(providerFor, new LocalWrites(LogFiles.App), (root, store) => new VolumeFeed(root, store, new DiagnosticLog(),settings),settings) { }
#endif
    private sealed record Member(RunLog Log, CancellationTokenSource Stop, PairLoop Loop, Task Running);
    internal sealed class DiagnosticLog(Host? host = null, string? id = null) : ILog
    {
        // Providers are shared by account; the run log belongs to the calling pair.
        internal static readonly AsyncLocal<ILog?> PairLog = new();
        public void Line(string text) { if ((PairLog.Value ?? host?.CurrentLog(id!) ?? (ILog?)LogFiles.App) is {} log) log.Line(text); else Console.Error.WriteLine(text); }
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Member> members = new();
    private readonly Dictionary<string, ILocalObserver> feeds = new(StringComparer.OrdinalIgnoreCase);
    private readonly LogFiles files = new();
    private readonly Dictionary<string, SyncRoot> roots = [];
    private volatile IReadOnlyList<PairDef> topology = [];
    internal string StartupState => stopped ? HostInfo.Stopping : Refusal != null ? ApiResult.Refused : started ? HostInfo.Ready : HostInfo.Starting;
    private readonly Dictionary<string, CancellationTokenSource> pauseWaits = [];
    private PeriodicTimer? settingsTick;
    private Task settingsWrites = Task.CompletedTask;
    private volatile bool started, stopped;
    internal readonly SemaphoreSlim Gate = new(1);
    internal EngineSettings Settings { get; }
    internal Db? Store { get; private set; }
    internal string? Refusal { get; private set; }
    private string database = null!;
    internal string Logs { get; private set; } = null!;
    internal Action StopIntake { get; private set; } = null!;

    /// <summary>The app settings the store's settings file holds; the defaults while there is no store, none before the host has started.</summary>
    internal AppSettings? AppSettings => started ? new(FixWindowsNames, DrivePreferences?.Drives) : null;
    internal IDrivePreferences? DrivePreferences => Store;
    internal bool FixWindowsNames => Store?.FixWindowsNames == true;
    internal PairLoop? Loop(string id) => members.GetValueOrDefault(id)?.Loop;
    /// <summary>Attaches the store; <paramref name="desktopFixNames"/> is the Desktop's old app fix-names file, taken once as the store opens.</summary>
    public void Attach(Db? store, string? refusal, string databasePath, string logDirectory, Action stopIntake, string? desktopFixNames = null)
        => (Store, Refusal, database, Logs, StopIntake, Names.DesktopFixNames) = (store, refusal, databasePath, logDirectory, stopIntake, desktopFixNames);

    /// <summary>Opens the existing database in the app data folder, or records why it cannot be opened, then attaches it with that folder's logs.
    /// A settings file with no database yet opens the store too, so its app settings apply and a file that cannot be used refuses the start.</summary>
    public async Task AttachAsync(string dataFolder, Action stopIntake, CancellationToken ct)
    {
        var path = ResourceNames.DatabasePath(dataFolder);
        (Db? existing, string? refusal) = (null, null);
        try { existing = await Db.OpenExistingAsync(path, local, ct, new DiagnosticLog()); }
        catch (Exception e) when (e is not (NotImplementedException or OperationCanceledException or OutOfMemoryException)) { refusal = e.Message; LogFiles.Result(nameof(AttachAsync), RunLog.FailureTag(e)); }
        Attach(existing, refusal, path, ResourceNames.LogDirectory(dataFolder), stopIntake, Path.Combine(dataFolder, HostNames.DesktopFolder, HostNames.DesktopFixNamesFile));
    }

    internal Task<IReadOnlyList<PairDef>> List(CancellationToken ct) => Store?.Pairs.ListAsync(ct) ?? Task.FromResult<IReadOnlyList<PairDef>>([]);
    public async Task StartAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { await StartLocked(ct); } finally { Gate.Release(); }
#if WINDOWS
        if (started) await Drives.RestoreDrives(ct);
#endif
    }
    private async Task StartLocked(CancellationToken ct)
    {
        if (started || stopped) return;
        if (Refusal != null) { LogFiles.Result(nameof(StartAsync),ApiResult.Refused); return; }
        await Names.ImportDesktopFixNames(ct);
        var pairs = await List(ct);
        files.Prune(Logs, TimeSpan.FromDays(Settings.LogRetentionDays), Settings.Clock.GetUtcNow(),
            e => new DiagnosticLog().Line(RunLog.FailureTag(e)), LogFiles.App);
        SetTopology(pairs);
        foreach (var pair in pairs) { await Launch(pair, ct); ScheduleResume(pair); }
        settingsTick = new(Settings.Backoff.RetryDelay(0), Settings.Clock);
        settingsWrites = RetrySettings(settingsTick);
        started = true; Changed(); LogFiles.Result(nameof(StartAsync), HostInfo.Ready);
        await local.TrimBinAsync(pairs.Select(p => p.LocalRoot), Settings.Clock, ct);
    }
    private async Task RetrySettings(PeriodicTimer tick)
    {
        while (await tick.WaitForNextTickAsync())
            if (Store is {} store) await store.RetrySettingsAsync();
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

    private PairLoop Entry(PairDef pair) => HostPairFactory.Entry(this, pair, feeds, observe, GetOrCreateBinding,
        () => EligibleRoot(pair.Id, SyncRoot.Paths(topology)), () => Publish(true,false));
    private SyncRoot GetOrCreateBinding(PairDef pair)
    {
        if (!roots.TryGetValue(pair.Id, out var binding)) roots.Add(pair.Id, binding = new(pair, new DiagnosticLog(this,pair.Id)));
        return binding;
    }
    internal SyncRoot BindingFor(PairDef pair)
    {
        if (!roots.ContainsKey(pair.Id)) Entry(pair);
        return roots[pair.Id];
    }
    internal static async Task<(RootIds Roots, DriveType? Type)> ReadRootsAsync(ILocalFiles files, string path, string remoteRoot, IRemoteReader reader, CancellationToken ct)
    {
        var (volume, file, type) = files.RootIdentity(path);
        var remote = await reader.RootIdAsync(remoteRoot, ct);
        return (new(volume, file, remote.FolderId, remote.NamespaceId), type);
    }
    // The store is made at the first save that needs one: a pair add or an app setting.
    internal async Task<Db> OpenStore(CancellationToken ct)
    {
        if (Store == null) { Directory.CreateDirectory(Path.GetDirectoryName(database)!); Store = await Db.OpenAsync(database, local, ct, new DiagnosticLog()); }
        return Store;
    }
    internal async Task Add(PairDef pair, CancellationToken ct)
    {
        var store = await OpenStore(ct);
        if (pair.Roots == null) {
            var (roots, type) = await ReadRoots(pair,ct);
            pair = pair with { Roots = roots, LocalDriveType = type };
        }
        await Change(await List(ct), pair, false, false, () => store.Pairs.AddAsync(pair, ct), ct);
        ActionStage(pair.Id, TextKey.StagePairAdded);
        ScheduleResume(pair);
    }
    internal async Task DetachAccount(IReadOnlyList<PairDef> pairs, string connectionId)
    {
        await Task.WhenAll(pairs.Where(p => p.ConnectionId == connectionId).Select(p => Cancel(p.Id)));
        foreach (var p in pairs.Where(p => p.ConnectionId == connectionId)) {
            heldRunners?.Remove(p.Id);
            if (roots.Remove(p.Id, out var root)) root.Disconnect();
        }
        Providers.Detach(connectionId);
    }
    internal async Task<SyncShark.Cli.Shared.Api.Removal> Remove(string id, string? choice, CancellationToken ct)
    {
        if (choice == OptionKeys.CancelValue) return new(ApiResult.Cancelled);
        if (choice is not (null or OptionKeys.DownloadValue or OptionKeys.NowValue)) throw new ArgumentException(nameof(choice));
        var before = await List(ct);
        var pair = before.Single(p => p.Id == id);
        if (choice == null && BoundIfAvailable(pair)) return new(SyncShark.Cli.Shared.Api.Removal.NeedsChoice,[OptionKeys.DownloadValue,OptionKeys.NowValue,OptionKeys.CancelValue]);
        await Change(before, pair, true, true, () => Store!.Pairs.RemoveAsync(id, ct), ct, now: choice == OptionKeys.NowValue, requireChoice: choice == null);
        await Sweep(pair, CancellationToken.None);
        CancelResume(id);
        RunReader.Evict(id);
        return new(choice is null ? "removed" : "forgotten");
    }
    internal static bool BoundIfAvailable(PairDef pair)
    {
        try { return SyncRoot.Binding(pair) == true; }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { return false; } // missing root folder or drive
    }
    internal void Pin(PairDef pair, string rel, bool pinned)
    {
        rel = PathNames.NormalizeRelative(rel);
        if (pair.Rules.ExcludedPaths().Covers(PathNames.Key(rel))) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyPathExcluded, (TextArg.Path, rel)));
        if (SyncRoot.Binding(pair) != true) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyNotEligible));
#if WINDOWS
        BindingFor(pair).Entry.Pin(rel, pinned);
#endif
    }
    internal ILocalFiles LocalFiles => local;
    // The device's stored form of a local path, or null when its name rule refuses it.
    internal string? LocalName(string path)
    {
        try { return local.LocalPath(path); }
        catch (ArgumentException) { return null; }
    }
    internal IRemoteReader RootReader(PairDef pair,CancellationToken ct) => Providers.Provider(pair.ConnectionId,ct).Reader;
    internal Task<(RootIds Roots, DriveType? Type)> ReadRoots(PairDef pair,CancellationToken ct) => ReadRootsAsync(local,pair.LocalRoot,pair.RemoteRoot,RootReader(pair,ct),ct);
    internal async Task Root(PairDef pair, FirstSyncRange? first, (RootIds Roots, DriveType? Type) sample, CancellationToken ct)
    {
        var (ids, type) = sample;
        var updated = pair with { Roots = ids, LastError = null, LocalDriveType = pair.Roots == ids ? pair.LocalDriveType : type };
        await Change(await List(ct), updated, false, first != null || pair.Roots != ids, () => Store!.Pairs.AcceptRootsAsync(updated, ids, first, ct), ct);
    }

    // Drain the old sessions first; keep every registration until every required physical walk has succeeded.
    private async Task Change(IReadOnlyList<PairDef> before, PairDef target, bool remove, bool reset,
        Func<Task> commit, CancellationToken ct, bool now = false, bool requireChoice = false)
    {
        var after = before.Where(p => p.Id != target.Id).ToList();
        if (!remove) after.Add(target);
        var prior = SyncRoot.Paths(before); var next = SyncRoot.Paths(after);
        var affected = before.Where(p => p.Id == target.Id || EligibleRoot(p.Id, prior) != EligibleRoot(p.Id, next)).ToArray();
        var restart = affected.Where(p => members.ContainsKey(p.Id)).Select(p => p.Id).ToHashSet();
        bool committed = false;
        try {
            await Task.WhenAll(affected.Select(p => Cancel(p.Id)));
            var owned = affected.Where(p => (p.Id == target.Id && reset || !EligibleRoot(p.Id, next)) &&
                (remove ? BoundIfAvailable(p) : SyncRoot.Binding(p) == true))
                .Select(p => (p.Id, Root: BindingFor(p))).ToArray();
            if (requireChoice && owned.Any(p => p.Id == target.Id)) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyRemoveChoices));
            foreach (var (id, root) in owned) {
                if (now && id == target.Id) continue;
                root.Connect();
#if WINDOWS
                try { await root.Entry.MaterializeAsync(ct); }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
                    throw new InvalidDataException(e.Message, e);
                }
#endif
            }
            if (!remove && (await ReadRoots(target,ct)).Roots != target.Roots) throw new InvalidDataException(nameof(target.Roots));
            foreach (var (_, root) in owned) {
                await root.Entry.ForgetLocalCursorAsync(ct); root.Unregister();
            }
            await commit(); committed = true; SetTopology(after);
            if (remove || reset) { if (roots.Remove(target.Id, out var root)) root.Disconnect(); }
            // An unpaused pair always has a loop: Launch skips a paused one, and a moved pair may have had none (its account was disconnected).
            if (!remove) restart.Add(target.Id);
        } finally {
            foreach (var p in (committed ? (IEnumerable<PairDef>)after : before).Where(p => restart.Contains(p.Id)))
                await Launch(p, CancellationToken.None);
        }
    }
    internal void RefreshIcon(PairDef pair)
    {
        try {
            if (roots.TryGetValue(pair.Id, out var root)) root.RefreshIcon(pair);
            else SyncRoot.RefreshRegistration(pair, !started && pair.Rules.Paused ? () => BindingFor(pair).Connect() : null);
        } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
            new DiagnosticLog().Line(RunLog.FailureTag(e)); // Shell presentation is best-effort; the saved pair is authoritative.
        }
    }
    internal Task Rules(PairDef pair, Func<PairRules, PairRules> edit, CancellationToken ct)
    {
        if (LiveMember(pair.Id)?.Loop is {} loop) return loop.UpdateRulesAsync(edit, ct);
        var pairs = Store!.Pairs;
        PairRules? before = null;
        return pairs.SetRulesAsync(pair.Id, rules => {
            before = rules;
            return edit(rules);
        }, ct, next =>
            (before!.Paused || heldRunners?.ContainsKey(next.Id) == true) &&
            before.Ignores.Except(next.Rules.Ignores).Any()
                ? PairLoop.Fold(pairs.RepairOwed(next.Id), true, null) : null);
    }
    internal async Task<bool> Retry(string id, string rel, CancellationToken ct, string? notice = null)
    {
        var result = await Store!.Pairs.RetryAsync(id, rel, ct, notice);
        if (result.Found) SignalRetry(id);
        return result.Found;
    }
    // Only wake the existing loop after the due rows commit. Retry never starts a Repair.
    internal void SignalRetry(string id) => Loop(id)?.Signal();
    internal string ShutdownReason = RunHistory.ServiceStopped;
    public async Task StopAsync(CancellationToken ct)
    {
#if WINDOWS
        await Drives.EndDrives();
#endif
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            stopped = true; Changed();
            settingsTick?.Dispose(); await settingsWrites;
            foreach (var id in pauseWaits.Keys.ToArray()) CancelResume(id);
            try { await Task.WhenAll(members.Keys.ToArray().Select(id => Cancel(id, ShutdownReason)));
                if (Store != null) await Store.RetrySettingsAsync(); }
            finally { try { foreach (var root in roots.Values) root.Disconnect();
                    await Task.WhenAll(feeds.Values.Select(f => f.DisposeAsync().AsTask())); }
                finally { if (Store != null) await Store.DisposeAsync(); Store = null; } }
            LogFiles.Result(nameof(StopAsync), ShutdownReason);
        } finally { Gate.Release(); }
    }
    private Task Sweep(PairDef pair, CancellationToken ct) => StageSweep.RecycleAsync(local, pair, ct, LogFiles.App); // StageSweep stays in Host.cs (layout rule)
}
