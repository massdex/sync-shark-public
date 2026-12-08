using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Host;

/// <summary>Owns the store, shared providers and feeds, and the cancellable membership of each pair.</summary>
public sealed partial class Host(Func<string, (IRemoteReader, IRemoteWriter)> providerFor)
{
    private sealed record Member(RunLog Log, CancellationTokenSource Stop, PairLoop Loop, Task Running);
    internal sealed class DiagnosticLog : ILog
    {
        // Providers are shared by account; the run log belongs to the calling pair.
        internal static readonly AsyncLocal<ILog?> PairLog = new();
        public void Line(string text) { if (PairLog.Value is {} log) log.Line(text); else Console.Error.WriteLine(text); }
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Member> members = new();
    private readonly Dictionary<string, VolumeFeed> feeds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (IRemoteReader Reader, IRemoteWriter Writer)> accounts = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> lastRepairs = new(); // Cancel runs for several pairs at once on stop/disconnect
    private readonly LogFiles files = new();
    private readonly Dictionary<string, SyncRoot> roots = [];
    private volatile IReadOnlyList<PairDef> topology = [];
    internal string StartupState => stopped ? HostInfo.Stopping : Refusal != null ? ApiResult.Refused : started ? HostInfo.Ready : HostInfo.Starting;
    private readonly Dictionary<string, CancellationTokenSource> pauseWaits = [];
    private volatile bool started, stopped;
    internal readonly SemaphoreSlim Gate = new(1);
    internal EngineSettings Settings { get; } = SettingsParser.Load();
    internal Db? Store { get; private set; }
    internal string? Refusal { get; private set; }
    private string database = null!, logs = null!;
    internal Action StopIntake { get; private set; } = null!;

    public void Attach(Db? store, string? refusal, string databasePath, string logDirectory, Action stopIntake)
        => (Store, Refusal, database, logs, StopIntake) = (store, refusal, databasePath, logDirectory, stopIntake);

    internal Task<IReadOnlyList<PairDef>> List(CancellationToken ct) => Store?.Pairs.ListAsync(ct) ?? Task.FromResult<IReadOnlyList<PairDef>>([]);
    internal (IRemoteReader Reader, IRemoteWriter Writer) Provider(string account)
    {
        lock (accounts) {
            if (!accounts.TryGetValue(account, out var result)) accounts.Add(account, result = providerFor(account));
            return result;
        }
    }
    public async Task StartAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { await StartLocked(ct); } finally { Gate.Release(); }
    }
    private async Task StartLocked(CancellationToken ct)
    {
        if (started || stopped || Refusal != null) return;
        var pairs = await List(ct);
        files.Prune(logs, TimeSpan.FromDays(Settings.LogRetentionDays), Settings.Clock.GetUtcNow());
        SetTopology(pairs);
        foreach (var pair in pairs) { Launch(pair); ScheduleResume(pair); }
        started = true; Changed();
        await RecycleBin.TrimAsync(pairs.Where(p => p.Enabled).Select(p => p.LocalRoot), Settings.Clock, ct);
    }
    internal Action<IReadOnlyList<PairDef>> PublishTopology { private get; init; } = ExplorerIntegration.Publish;
    private void SetTopology(IReadOnlyList<PairDef> pairs)
    {
        topology = pairs;
        try { PublishTopology(pairs); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { new DiagnosticLog().Line(RunLog.FailureTag(e)); }
    }

    private PairLoop Entry(PairDef pair, ILog log)
    {
        var root = Path.GetPathRoot(pair.LocalRoot)!;
        if (!feeds.TryGetValue(root, out var feed)) {
            feeds.Add(root, feed = new VolumeFeed(root, Store!.Observed, new DiagnosticLog()));
            _ = feed.RunAsync(CancellationToken.None);
        }
        if (!roots.TryGetValue(pair.Id, out var binding)) roots.Add(pair.Id, binding = new(pair, new DiagnosticLog()));
        return binding.Entry = new PairLoop(pair, Store!, feed, () => Provider(pair.ConnectionId), Settings, log, Settings.Clock,
            () => binding.State(SyncRoot.Eligible(pair.Id, SyncRoot.Paths(topology))), binding.SetBound,() => Changed());
    }
    private SyncRoot BindingFor(PairDef pair)
    {
        if (!roots.ContainsKey(pair.Id)) Entry(pair, new DiagnosticLog());
        return roots[pair.Id];
    }
    private void Launch(PairDef pair, bool repair = false, bool requested = false)
    {
        if (stopped || members.TryGetValue(pair.Id, out var previous) && !previous.Running.IsCompleted) return;
        RefreshIcon(pair); // Registered pairs stay visible in Explorer even when their loop is disabled.
        if (!pair.Enabled || pair.Rules.Paused) return;
        if (previous != null) {
            members.TryRemove(pair.Id,out _); previous.Log.Dispose(); previous.Stop.Dispose();
        }
        var run = ResourceNames.NewId();
        var path = files.Resolve(logs, pair.Id, run) ?? throw new InvalidDataException(pair.Id);
        var log = new RunLog(files, path, Settings.LogBufferCharacters,run,Changed);
        var stop = new CancellationTokenSource();
        var loop = Entry(pair, log);
        if (repair) loop.RequestRepair();
        log.StartSession(requested);
        var running = Task.Run(async () => { DiagnosticLog.PairLog.Value = log; try { await loop.RunAsync(stop.Token); } finally { log.FinishSession(); } });
        members[pair.Id] = new(log,stop,loop,running);
        Changed();
        _ = running.ContinueWith(task => { log.End(); lastRepairs.TryRemove(pair.Id,out _); Changed(); },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    private async Task Cancel(string id, string reason = RunHistory.Completed)
    {
        if (!members.TryRemove(id, out var member)) return;
        member.Log.StopReason = reason;
        try { await member.Stop.CancelAsync(); await member.Running; }
        catch (OperationCanceledException) when (member.Stop.IsCancellationRequested) { }
        finally {
            lastRepairs.TryRemove(id,out _);
            member.Log.Dispose(); member.Stop.Dispose();
        }
    }
    internal async Task Restart(string id, CancellationToken ct)
    {
        await Cancel(id);
        if ((await List(ct)).FirstOrDefault(p => p.Id == id) is {} pair) Launch(pair);
    }
    internal static async Task<RootIds> ReadRootsAsync(string path, string remoteRoot, IRemoteReader reader, CancellationToken ct)
    {
        var (local, _) = DriveIdentity.Read(path);
        var remote = await reader.RootIdAsync(remoteRoot, ct);
        var file = local.FileIdHigh is {} high ? FormattableString.Invariant($"{high}:{local.FileId}") : local.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new(unchecked((long)local.VolumeSerialNumber), file, remote.FolderId, remote.NamespaceId);
    }
    internal async Task Add(PairDef pair, CancellationToken ct)
    {
        if (Store == null) { Directory.CreateDirectory(Path.GetDirectoryName(database)!); Store = await Db.OpenAsync(database, ct); }
        if (pair.Roots == null) pair = pair with { Roots = await ReadRoots(pair,ct) };
        await Change(await List(ct), pair, false, false, () => Store.Pairs.AddAsync(pair, ct), ct);
        ActionStage(pair.Id, TextKey.StagePairAdded);
        ScheduleResume(pair);
    }
    internal async Task DetachAccount(IReadOnlyList<PairDef> pairs, string connectionId)
    {
        await Task.WhenAll(pairs.Where(p => p.ConnectionId == connectionId).Select(p => Cancel(p.Id)));
        foreach (var p in pairs.Where(p => p.ConnectionId == connectionId))
            if (roots.Remove(p.Id, out var root)) root.Disconnect();
        lock (accounts) accounts.Remove(connectionId);
    }
    internal async Task<SyncShark.Cli.Shared.Api.Removal> Remove(string id, string? choice, CancellationToken ct)
    {
        if (choice == OptionKeys.CancelValue) return new("cancelled");
        if (choice is not (null or OptionKeys.DownloadValue or OptionKeys.NowValue)) throw new ArgumentException(nameof(choice));
        var before = await List(ct);
        var pair = before.Single(p => p.Id == id);
        if (choice == null && BoundIfAvailable(pair)) return new(SyncShark.Cli.Shared.Api.Removal.NeedsChoice,[OptionKeys.DownloadValue,OptionKeys.NowValue,OptionKeys.CancelValue]);
        await Change(before, pair, true, true, () => Store!.Pairs.RemoveAsync(id, ct), ct, now: choice == OptionKeys.NowValue, requireChoice: choice == null);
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
        BindingFor(pair).Entry.Pin(rel, pinned);
    }
    internal IRemoteReader RootReader(PairDef pair) => Provider(pair.ConnectionId).Reader;
    internal bool StillBound(PairDef pair,IRemoteReader reader) { lock(accounts) return accounts.TryGetValue(pair.ConnectionId,out var p) && ReferenceEquals(reader,p.Reader); }
    internal Task<RootIds> ReadRoots(PairDef pair,CancellationToken ct) => ReadRootsAsync(pair.LocalRoot,pair.RemoteRoot,Provider(pair.ConnectionId).Reader,ct);
    internal async Task Root(PairDef pair, FirstSyncRange? first, RootIds ids, CancellationToken ct)
    {
        var keep = first == null;
        var updated = pair with { Roots = ids, LastError = null };
        await Change(await List(ct), updated, false, !keep || pair.Roots != ids, () => Store!.Pairs.AcceptRootsAsync(pair.Id, ids, first, ct), ct, repair: keep);
    }

    // Drain the old sessions first; keep every registration until every required physical walk has succeeded.
    private async Task Change(IReadOnlyList<PairDef> before, PairDef target, bool remove, bool reset,
        Func<Task> commit, CancellationToken ct, bool now = false, bool repair = false, bool requireChoice = false)
    {
        var after = before.Where(p => p.Id != target.Id).ToList();
        if (!remove) after.Add(target);
        var prior = SyncRoot.Paths(before); var next = SyncRoot.Paths(after);
        var affected = before.Where(p => p.Id == target.Id || SyncRoot.Eligible(p.Id, prior) != SyncRoot.Eligible(p.Id, next)).ToArray();
        var restart = affected.Where(p => members.ContainsKey(p.Id)).Select(p => p.Id).ToHashSet();
        bool committed = false;
        try {
            await Task.WhenAll(affected.Select(p => Cancel(p.Id)));
            var owned = affected.Where(p => (p.Id == target.Id && reset || !SyncRoot.Eligible(p.Id, next)) &&
                (remove ? BoundIfAvailable(p) : SyncRoot.Binding(p) == true))
                .Select(p => (p.Id, Root: BindingFor(p))).ToArray();
            if (requireChoice && owned.Any(p => p.Id == target.Id)) throw new InvalidDataException(Text.Get(TextKey.OnlineOnlyRemoveChoices));
            foreach (var (id, root) in owned) {
                if (now && id == target.Id) continue;
                root.Connect();
                try { await root.Entry.MaterializeAsync(ct); }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
                    throw new InvalidDataException(e.Message, e);
                }
            }
            foreach (var (_, root) in owned) {
                await root.Entry.ForgetLocalCursorAsync(ct); root.Unregister();
            }
            await commit(); committed = true; SetTopology(after);
            if (remove || reset) { if (roots.Remove(target.Id, out var root)) root.Disconnect(); }
            if (!remove && !before.Any(p => p.Id == target.Id)) restart.Add(target.Id);
        } finally {
            foreach (var p in (committed ? (IEnumerable<PairDef>)after : before).Where(p => restart.Contains(p.Id)))
                Launch(p, committed && repair && p.Id == target.Id);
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
    /// <summary>One Save of folder states: I/O first, then one store transaction; Preview writes nothing.</summary>
    internal async Task<FolderStates> SaveFolders(PairDef pair, IReadOnlyList<FolderStateChange> changes, bool preview, CancellationToken ct) {
        var rows = changes.Select(c => FolderStatePlan.Parse(c, Settings)).ToArray();
        var loop = members.GetValueOrDefault(pair.Id)?.Loop;
        var caught = new HashSet<string>(PathNames.Comparer);
        var children = new Dictionary<string, IReadOnlyList<string>>(PathNames.Comparer);
        var stored = pair.Rules.ExcludedPaths();
        foreach (var row in rows) {
            var key = PathNames.Key(row.Path);
            if (preview || row.Target == null && !row.Synced) continue;
            if (row.Target == Kept.Both && !stored.Covers(key) && loop != null && await loop.CaughtUpAsync(row.Path, ct)) caught.Add(key);
            if (row.Synced && !pair.Rules.Exclusions.Any(e => PathNames.Key(e.Path) == key))
                foreach (var folder in PathNames.Ancestors(row.Path).Where(a => stored.Covers(PathNames.Key(a)))) children[folder] = await Children(pair, folder, ct);
            // Kept on the PC must hold the bytes: online-only files are downloaded first; on failure nothing changes.
            if (row.Target == Kept.Local && BoundIfAvailable(pair)) await BindingFor(pair).Entry.MaterializeAsync(ct, row.Path);
        }
        var facts = new FolderStatePlan.Facts(caught, folder => children.GetValueOrDefault(folder) ?? []);
        var now = Settings.Clock.GetUtcNow();
        if (preview) {
            var (_, _, outcomes) = new FolderStatePlan(pair, key => Store!.Pairs.Find(pair.Id, key), now).Apply(rows, facts);
            return new(outcomes.Select(o => WithCounts(pair, o)).ToArray(), pair.Rules);
        }
        var (rules, result) = await Store!.Pairs.SaveRulesAsync(pair.Id, (def, find) => {
            var (next, effects, outcomes) = new FolderStatePlan(def, find, now).Apply(rows, facts);
            return (next, effects, (next, outcomes));
        }, ct);
        loop?.RulesSaved(rules);
        return new(result, rules);
    }
    // Counts come from Sync Shark's records: the side a removal empties, the side a copy reads, otherwise the PC side.
    private FolderStateOutcome WithCounts(PairDef pair, FolderStateOutcome row) {
        if (row.Counts == FolderStateOutcome.NotKnown) return row;
        var side = row.Outcome is FolderStateOutcome.RemoveDropbox or FolderStateOutcome.CopyToPc ? Side.Remote : Side.Local;
        var (files, bytes) = Store!.Pairs.Counts(pair.Id, PathNames.Key(row.Path), side);
        return row with { Files = files, Bytes = bytes };
    }
    private async Task<IReadOnlyList<string>> Children(PairDef pair, string folder, CancellationToken ct) {
        var names = new HashSet<string>(PathNames.Comparer);
        var local = Path.Combine(SyncRoot.Physical(pair.LocalRoot), folder);
        if (Directory.Exists(local)) foreach (var child in new DirectoryInfo(local).EnumerateFileSystemInfos()) names.Add(child.Name);
        await foreach (var page in RootReader(pair).ChildrenAsync(PathNames.RootedDropboxPath(pair.RemoteRoot, folder), ct)) {
            foreach (var child in page.Entries) if (child.Facts != null) names.Add(PathNames.Name(child.Path));
            if (!page.HasMore) break;
        }
        return names.ToArray();
    }
    internal Task Rules(PairDef pair, PairRules rules, string range, CancellationToken ct) =>
        members.GetValueOrDefault(pair.Id)?.Loop is {} loop ? loop.UpdateRulesAsync(rules, range, ct) : Store!.Pairs.SetRulesAsync(pair.Id, rules, ct);
    internal (PairStatus? Status,RunLog? Log,PairActivityInfo? Activity) LivePair(string id) =>
        members.TryGetValue(id,out var m) && !m.Stop.IsCancellationRequested && !m.Running.IsCompleted ? (m.Loop.Status,m.Log,m.Loop.Activity) : default;
    internal PairStatus? Progress(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Loop.Status : null;
    internal async Task<(SyncShark.Cli.Shared.Api.RepairSpan? Latest,DateTimeOffset? Success,bool Complete)> History(string id,CancellationToken ct) {
        if (!lastRepairs.TryGetValue(id,out var prior)) {
            prior = await files.History(logs,id,Settings.LogReadBufferBytes,ct);
            if (prior.Complete) lastRepairs.TryAdd(id,prior);
        }
        var live = CurrentLog(id)?.Snapshot.Last;
        if (live != null && (prior.Latest == null || live.EndTime >= prior.Latest.EndTime)) prior.Latest = live;
        if (Progress(id)?.LastRepairEnd is {} at && (prior.Success == null || at>prior.Success)) prior.Success = at;
        return prior;
    }
    private Member Active(PairDef pair) => pair.Enabled && members.TryGetValue(pair.Id,out var member) && !member.Running.IsCompleted ? member :
        throw new InvalidDataException(pair.LastError ?? Text.Get(TextKey.PairDisabled,(TextArg.Pair,pair.Id)));
    internal Task<RunEvent?> Follow(PairDef pair,bool showFiles,Func<RunEvent?,Task> progress,CancellationToken ct) {
        var member = Active(pair);
        return new LiveOutput().FollowAsync(member.Log,() => member.Loop.RequestRepair(),showFiles,progress,Settings,member.Log.Ended,ct);
    }
    internal async Task<bool> Retry(string id, string rel, CancellationToken ct)
    {
        var result = await Store!.Pairs.RetryAsync(id, rel, ct);
        if (result.Found) members.GetValueOrDefault(id)?.Loop?.RequestRepair(PathNames.Key(rel));
        return result.Found;
    }
    internal string shutdownReason = RunHistory.ServiceStopped;
    public async Task StopAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            stopped = true; Changed();
            foreach (var id in pauseWaits.Keys.ToArray()) CancelResume(id);
            try { await Task.WhenAll(members.Keys.ToArray().Select(id => Cancel(id, shutdownReason))); }
            finally { try { foreach (var root in roots.Values) root.Disconnect();
                    await Task.WhenAll(feeds.Values.Select(f => f.DisposeAsync().AsTask())); }
                finally { if (Store != null) await Store.DisposeAsync(); Store = null; } }
        } finally { Gate.Release(); }
    }
}
