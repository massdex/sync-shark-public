using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
namespace SyncShark.Host;

/// <summary>Owns the store, shared providers and feeds, and the cancellable membership of each pair. The platform supplies its
/// local files and one change observer per volume root; an app may run the host in its own process.</summary>
public sealed partial class Host(Func<string, (IRemoteReader, IRemoteWriter, IAccountFiles?)> providerFor, ILocalFiles local,
    Func<string, IObservedStore, ILocalObserver> observe, EngineSettings? settings = null)
{
#if WINDOWS
    /// <summary>The Windows host: held-handle local files and one change-journal reader per volume.</summary>
    public Host(Func<string, (IRemoteReader, IRemoteWriter, IAccountFiles?)> providerFor)
        : this(providerFor, SettingsParser.Load()) { }
    private Host(Func<string, (IRemoteReader, IRemoteWriter, IAccountFiles?)> providerFor, EngineSettings settings)
        : this(providerFor, new LocalWrites(), (root, store) => new VolumeFeed(root, store, new DiagnosticLog(),settings),settings) { }
#endif
    private sealed record Member(RunLog Log, CancellationTokenSource Stop, PairLoop Loop, Task Running);
    internal sealed class DiagnosticLog : ILog
    {
        // Providers are shared by account; the run log belongs to the calling pair.
        internal static readonly AsyncLocal<ILog?> PairLog = new();
        public void Line(string text) { if (PairLog.Value is {} log) log.Line(text); else Console.Error.WriteLine(text); }
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Member> members = new();
    private readonly Dictionary<string, ILocalObserver> feeds = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<(IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files)>>> accounts = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> lastRepairs = new(); // Cancel runs for several pairs at once on stop/disconnect
    private readonly LogFiles files = new();
    private readonly Dictionary<string, SyncRoot> roots = [];
    private volatile IReadOnlyList<PairDef> topology = [];
    internal string StartupState => stopped ? HostInfo.Stopping : Refusal != null ? ApiResult.Refused : started ? HostInfo.Ready : HostInfo.Starting;
    private readonly Dictionary<string, CancellationTokenSource> pauseWaits = [];
    private PeriodicTimer? settingsTick;
    private Task settingsWrites = Task.CompletedTask;
    private volatile bool started, stopped;
    internal readonly SemaphoreSlim Gate = new(1);
    internal EngineSettings Settings { get; } = settings ?? SettingsParser.Load();
    internal Db? Store { get; private set; }
    internal string? Refusal { get; private set; }
    private string database = null!, logs = null!;
    internal Action StopIntake { get; private set; } = null!;

    /// <summary>Attaches the store; <paramref name="desktopFixNames"/> is the Desktop's old app fix-names file, taken once as the store opens.</summary>
    public void Attach(Db? store, string? refusal, string databasePath, string logDirectory, Action stopIntake, string? desktopFixNames = null)
        => (Store, Refusal, database, logs, StopIntake, this.desktopFixNames) = (store, refusal, databasePath, logDirectory, stopIntake, desktopFixNames);

    /// <summary>Opens the existing database in the app data folder, or records why it cannot be opened, then attaches it with that folder's logs.
    /// A settings file with no database yet opens the store too, so its app settings apply and a file that cannot be used refuses the start.</summary>
    public async Task AttachAsync(string dataFolder, Action stopIntake, CancellationToken ct)
    {
        var path = ResourceNames.DatabasePath(dataFolder);
        (Db? existing, string? refusal) = (null, null);
        try { existing = await Db.OpenExistingAsync(path, local, ct, new DiagnosticLog()); }
        catch (Exception e) when (e is not (NotImplementedException or OperationCanceledException or OutOfMemoryException)) { refusal = e.Message; }
        Attach(existing, refusal, path, ResourceNames.LogDirectory(dataFolder), stopIntake, Path.Combine(dataFolder, DesktopFolder, DesktopFixNamesFile));
    }

    internal Task<IReadOnlyList<PairDef>> List(CancellationToken ct) => Store?.Pairs.ListAsync(ct) ?? Task.FromResult<IReadOnlyList<PairDef>>([]);
    internal (IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files) Provider(string account, CancellationToken ct)
    {
        var entry = accounts.GetOrAdd(account, static (id, create) => new(() => Task.Run(() => create(id))), providerFor);
        try {
            var result = entry.Value.WaitAsync(ct).GetAwaiter().GetResult();
            if (accounts.TryGetValue(account, out var current) && current == entry) return result;
            throw new KeyNotFoundException(); // Detached while verifying this account.
        } catch when (entry.Value.IsFaulted || entry.Value.IsCanceled) { accounts.TryRemove(new(account, entry)); throw; }
    }
    public async Task StartAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { await StartLocked(ct); } finally { Gate.Release(); }
#if WINDOWS
        if (started) await RestoreDrives(ct);
#endif
    }
    private async Task StartLocked(CancellationToken ct)
    {
        if (started || stopped || Refusal != null) return;
        await ImportDesktopFixNames(ct);
        var pairs = await List(ct);
        files.Prune(logs, TimeSpan.FromDays(Settings.LogRetentionDays), Settings.Clock.GetUtcNow(),
            e => new DiagnosticLog().Line(RunLog.FailureTag(e)));
        SetTopology(pairs);
        foreach (var pair in pairs) { await Launch(pair, ct); ScheduleResume(pair); }
        settingsTick = new(Settings.Backoff.RetryDelay(0), Settings.Clock);
        settingsWrites = RetrySettings(settingsTick);
        started = true; Changed();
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

    internal Func<CancellationToken,(IRemoteReader Reader, IRemoteWriter Writer)> ObserverProvider(string account)
    {
        IRemoteReader? source = null, observer = null;
        var observerGate = new object();
        return ct => {
            var (reader, writer, _) = Provider(account, ct);
            lock (observerGate) {
                if (source != reader) { source = reader; observer = reader is SyncShark.Dropbox.DropboxProvider dbx ? dbx.ForObserver() : reader; }
                return (observer!, writer);
            }
        };
    }
    private PairLoop Entry(PairDef pair, ILog log)
    {
        var root = Path.GetPathRoot(pair.LocalRoot)!;
        if (!feeds.TryGetValue(root, out var feed)) {
            feeds.Add(root, feed = observe(root, Store!.Observed));
            _ = feed.RunAsync(CancellationToken.None);
        }
        if (!roots.TryGetValue(pair.Id, out var binding)) roots.Add(pair.Id, binding = new(pair, new DiagnosticLog()));
        return binding.Entry = new PairLoop(pair, Store!, feed, local, ObserverProvider(pair.ConnectionId), Settings, log, Settings.Clock,
            () => binding.State(EligibleRoot(pair.Id, SyncRoot.Paths(topology))), binding.SetBound,() => Changed(), () => FixWindowsNames) { ActivityChanged=() => Publish(true,false) };
    }
    private SyncRoot BindingFor(PairDef pair)
    {
        if (!roots.ContainsKey(pair.Id)) Entry(pair, new DiagnosticLog());
        return roots[pair.Id];
    }
    internal static async Task<RootIds> ReadRootsAsync(ILocalFiles files, string path, string remoteRoot, IRemoteReader reader, CancellationToken ct)
    {
        var (volume, file) = files.RootIdentity(path);
        var remote = await reader.RootIdAsync(remoteRoot, ct);
        return new(volume, file, remote.FolderId, remote.NamespaceId);
    }
    // The store is made at the first save that needs one: a pair add or an app setting.
    private async Task<Db> OpenStore(CancellationToken ct)
    {
        if (Store == null) { Directory.CreateDirectory(Path.GetDirectoryName(database)!); Store = await Db.OpenAsync(database, local, ct, new DiagnosticLog()); }
        return Store;
    }
    internal async Task Add(PairDef pair, CancellationToken ct)
    {
        var store = await OpenStore(ct);
        if (pair.Roots == null) pair = pair with { Roots = await ReadRoots(pair,ct) };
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
        accounts.TryRemove(connectionId, out _);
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
        lastRepairs.TryRemove(id, out _);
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
        if (pair.Rules.ExcludedPaths().Covers(rel)) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyPathExcluded, (TextArg.Path, rel)));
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
    internal IRemoteReader RootReader(PairDef pair,CancellationToken ct) => Provider(pair.ConnectionId,ct).Reader;
    internal bool StillBound(PairDef pair,IRemoteReader reader) => accounts.TryGetValue(pair.ConnectionId,out var p) && p.IsValueCreated && p.Value.IsCompletedSuccessfully && ReferenceEquals(reader,p.Value.Result.Reader);
    internal Task<RootIds> ReadRoots(PairDef pair,CancellationToken ct) => ReadRootsAsync(local,pair.LocalRoot,pair.RemoteRoot,RootReader(pair,ct),ct);
    internal async Task Root(PairDef pair, FirstSyncRange? first, RootIds ids, CancellationToken ct)
    {
        var keep = first == null;
        var updated = pair with { Roots = ids, LastError = null };
        await Change(await List(ct), updated, false, !keep || pair.Roots != ids, () => Store!.Pairs.AcceptRootsAsync(updated, ids, first, ct), ct, repair: keep);
    }

    // Drain the old sessions first; keep every registration until every required physical walk has succeeded.
    private async Task Change(IReadOnlyList<PairDef> before, PairDef target, bool remove, bool reset,
        Func<Task> commit, CancellationToken ct, bool now = false, bool repair = false, bool requireChoice = false)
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
            if (!remove && await ReadRoots(target,ct) != target.Roots) throw new InvalidDataException(nameof(target.Roots));
            foreach (var (_, root) in owned) {
                await root.Entry.ForgetLocalCursorAsync(ct); root.Unregister();
            }
            await commit(); committed = true; SetTopology(after);
            if (remove || reset) { if (roots.Remove(target.Id, out var root)) root.Disconnect(); }
            // An unpaused pair always has a loop: Launch skips a paused one, and a moved pair may have had none (its account was disconnected).
            if (!remove) restart.Add(target.Id);
        } finally {
            foreach (var p in (committed ? (IEnumerable<PairDef>)after : before).Where(p => restart.Contains(p.Id)))
                await Launch(p, CancellationToken.None, committed && repair && p.Id == target.Id);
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
    internal Task Rules(PairDef pair, PairRules rules, CancellationToken ct) =>
        members.GetValueOrDefault(pair.Id)?.Loop is {} loop ? loop.UpdateRulesAsync(rules, ct) : Store!.Pairs.SetRulesAsync(pair.Id, rules, ct);
    internal async Task<bool> Retry(string id, string rel, CancellationToken ct, string? notice = null)
    {
        var result = await Store!.Pairs.RetryAsync(id, rel, ct, notice);
        if (result.Found) members.GetValueOrDefault(id)?.Loop?.Signal(); // The due row is decided again; a Retry never starts a Repair.
        return result.Found;
    }
    internal string shutdownReason = RunHistory.ServiceStopped;
    public async Task StopAsync(CancellationToken ct)
    {
#if WINDOWS
        await EndDrives();
#endif
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            stopped = true; Changed();
            settingsTick?.Dispose(); await settingsWrites;
            foreach (var id in pauseWaits.Keys.ToArray()) CancelResume(id);
            try { await Task.WhenAll(members.Keys.ToArray().Select(id => Cancel(id, shutdownReason)));
                if (Store != null) await Store.RetrySettingsAsync(); }
            finally { try { foreach (var root in roots.Values) root.Disconnect();
                    await Task.WhenAll(feeds.Values.Select(f => f.DisposeAsync().AsTask())); }
                finally { if (Store != null) await Store.DisposeAsync(); Store = null; } }
        } finally { Gate.Release(); }
    }
    private Task Sweep(PairDef pair, CancellationToken ct) => StageSweep.RecycleAsync(local, pair, ct); // StageSweep stays in Host.cs (layout rule)
}
