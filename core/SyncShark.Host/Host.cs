using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Host;

/// <summary>Owns the store, shared providers and feeds, and the cancellable membership of each pair.</summary>
public sealed class Host(Func<PairDef, (IRemoteReader, IRemoteWriter)> providerFor)
{
    private sealed record Member(RunLog Log, CancellationTokenSource Stop, PairLoop Loop, Task Running);
    internal sealed class DiagnosticLog : ILog
    {
        // Providers are shared by account; the run log belongs to the calling pair.
        internal static readonly AsyncLocal<ILog?> PairLog = new();
        public void Line(string text) { if (PairLog.Value is {} log) log.Line(text); else Console.Error.WriteLine(text); }
    }
    private readonly Dictionary<string, Member> members = new();
    private readonly Dictionary<string, VolumeFeed> feeds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (IRemoteReader Reader, IRemoteWriter Writer)> accounts = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset?> lastRepairs = new(); // Cancel runs for several pairs at once on stop/disconnect
    private readonly LogFiles files = new();
    private bool allPaused, started, stopped;
    internal readonly SemaphoreSlim Gate = new(1);
    internal EngineSettings Settings { get; } = SettingsParser.Load();
    internal Db? Store { get; private set; }
    internal string? Refusal { get; private set; }
    private string database = null!, logs = null!;
    internal Action StopIntake { get; private set; } = null!;

    public void Attach(Db? store, string? refusal, string databasePath, string logDirectory, Action stopIntake)
        => (Store, Refusal, database, logs, StopIntake) = (store, refusal, databasePath, logDirectory, stopIntake);

    internal Task<IReadOnlyList<PairDef>> List(CancellationToken ct) => Store?.Pairs.ListAsync(ct) ?? Task.FromResult<IReadOnlyList<PairDef>>([]);
    private (IRemoteReader Reader, IRemoteWriter Writer) Provider(PairDef pair)
    {
        lock (accounts) {
            if (!accounts.TryGetValue(pair.ConnectionId, out var result)) accounts.Add(pair.ConnectionId, result = providerFor(pair));
            return result;
        }
    }
    public async Task StartAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { await StartLocked(ct); } finally { Gate.Release(); }
    }
    internal async Task StartLocked(CancellationToken ct)
    {
        if (started || stopped || Refusal != null) return;
        var pairs = await List(ct);
        files.Prune(logs, TimeSpan.FromDays(Settings.LogRetentionDays), Settings.Clock.GetUtcNow());
        foreach (var pair in pairs) Launch(pair);
        started = true;
        await RecycleBin.TrimAsync(pairs.Where(p => p.Enabled).Select(p => p.LocalRoot), Settings.Clock, ct);
    }
    private void Launch(PairDef pair, bool repair = false)
    {
        if (stopped || !pair.Enabled || allPaused || members.ContainsKey(pair.Id)) return;
        var root = Path.GetPathRoot(pair.LocalRoot)!;
        if (!feeds.TryGetValue(root, out var feed)) {
            feeds.Add(root, feed = new VolumeFeed(root, Store!.Observed, new DiagnosticLog()));
            _ = feed.RunAsync(CancellationToken.None);
        }
        var path = files.Resolve(logs, pair.Id, ResourceNames.NewId()) ?? throw new InvalidDataException(pair.Id);
        var log = new RunLog(files, path, Settings.LogBufferCharacters);
        var stop = new CancellationTokenSource();
        var loop = new PairLoop(pair, Store!, feed, () => Provider(pair), Settings, log, Settings.Clock);
        if (repair) loop.RequestRepair();
        members.Add(pair.Id, new(log, stop, loop, Task.Run(async () => { DiagnosticLog.PairLog.Value = log; await loop.RunAsync(stop.Token); }, stop.Token)));
    }
    private async Task Cancel(string id)
    {
        if (!members.Remove(id, out var member)) return;
        try { await member.Stop.CancelAsync(); await member.Running; }
        catch (OperationCanceledException) when (member.Stop.IsCancellationRequested) { }
        finally {
            if (member.Loop.Status.LastRepairEnd is {} at) lastRepairs[id] = at;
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
        var reader = Provider(pair).Reader;
        pair = pair with { Roots = await ReadRootsAsync(pair.LocalRoot, pair.RemoteRoot, reader, ct) };
        await Store.Pairs.AddAsync(pair, ct); Launch(pair);
    }
    internal async Task DetachAccount(IReadOnlyList<PairDef> pairs, string connectionId)
    {
        await Task.WhenAll(pairs.Where(p => p.ConnectionId == connectionId).Select(p => Cancel(p.Id)));
        lock (accounts) accounts.Remove(connectionId);
    }
    internal async Task Remove(string id, CancellationToken ct)
    {
        await Cancel(id); await Store!.Pairs.RemoveAsync(id, ct); lastRepairs.TryRemove(id, out _);
    }
    internal async Task Root(PairDef pair, bool keep, CancellationToken ct)
    {
        var roots = await ReadRootsAsync(pair.LocalRoot, pair.RemoteRoot, Provider(pair).Reader, ct);
        await Cancel(pair.Id);
        if (!keep) await Store!.Pairs.ResetForFirstSyncAsync(pair.Id, ct);
        await Store!.Pairs.SetRootsAsync(pair.Id, roots, ct);
        await Store.Pairs.SetPairErrorAsync(pair.Id, null, ct);
        Launch(pair with { Roots = roots, FirstSyncDone = keep && pair.FirstSyncDone, LastError = null }, keep);
    }
    internal Task Rules(PairDef pair, PairRules rules, string range, CancellationToken ct) =>
        members.GetValueOrDefault(pair.Id)?.Loop is {} loop ? loop.UpdateRulesAsync(rules, range, ct) : Store!.Pairs.SetRulesAsync(pair.Id, rules, ct);
    internal async Task Pause(string? id, bool pause, CancellationToken ct)
    {
        if (id == null) allPaused = pause;
        foreach (var pair in (await List(ct)).Where(p => id == null || p.Id == id)) {
            if (pause) await Cancel(pair.Id); else Launch(pair);
        }
    }
    internal PairStatus? Progress(string id) => members.GetValueOrDefault(id)?.Loop?.Status;
    internal async Task<DateTimeOffset?> LastRepairEnd(string id, CancellationToken ct)
    {
        if (Progress(id)?.LastRepairEnd is {} live) return live;
        if (lastRepairs.TryGetValue(id, out var end)) return end;
        var history = await files.LastRepairEnd(logs, id, Settings.LogReadBufferBytes, ct);
        if (history.Complete) lastRepairs[id] = history.End;
        return history.End;
    }
    internal Task<int> Repair(PairDef pair, bool showFiles, TextWriter output, CancellationToken ct)
    {
        var member = members.GetValueOrDefault(pair.Id);
        if (!pair.Enabled || member?.Loop is not {} loop || member.Running.IsCompleted)
            throw new InvalidDataException(pair.LastError ?? Text.Get(TextKey.PairDisabled, (TextArg.Pair, pair.Id)));
        return new LiveOutput().WaitAsync(member.Log, () => loop.RequestRepair(), showFiles, output, Settings, member.Stop.Token, ct);
    }
    internal async Task<bool> Retry(string id, string rel, CancellationToken ct)
    {
        var result = await Store!.Pairs.RetryAsync(id, rel, ct);
        if (result.Found) members.GetValueOrDefault(id)?.Loop?.RequestRepair(PathNames.Key(rel));
        return result.Found;
    }
    public async Task StopAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            stopped = true;
            try { await Task.WhenAll(members.Keys.ToArray().Select(Cancel)); }
            finally { try { await Task.WhenAll(feeds.Values.Select(f => f.DisposeAsync().AsTask())); }
                finally { if (Store != null) await Store.DisposeAsync(); Store = null; } }
        } finally { Gate.Release(); }
    }
}
