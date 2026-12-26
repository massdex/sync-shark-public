using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Cases.Tests.Fakes;
using SyncShark.Dropbox;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>The engine under one case: its database, observer and pair loops, from open to shutdown, and every bounded wait for them.</summary>
internal sealed class CaseEngine(CaseContext context)
{
    private const string parent = "Parent";
    private readonly Dictionary<string, (CancellationTokenSource Stop, Task Task)> running = [];
    private CancellationTokenSource stop = null!;
    private Task feed = Task.CompletedTask;

    internal string DatabaseFile => context.Pc.At("fixture.sqlite");
    internal Db Db { get; private set; } = null!;
    internal ILocalObserver Volume { get; private set; } = null!;
    internal Dictionary<string, RunningPair> Pairs { get; } = [];
    internal IEnumerable<Task> Tasks => running.Values.Select(x => x.Task).Append(feed);

    /// <summary>Seeds the device's tree and opens the engine without a pair.</summary>
    internal async Task Setup()
    {
        Directory.CreateDirectory(context.Pc.At(parent));
        foreach (var e in context.Row.Setup.PcTree)
            context.Pc.Seed(parent, e);
        await Open();
    }

    /// <summary>The process dies here: every task of the engine is cancelled, nothing is saved.</summary>
    internal void Crash() => stop.Cancel();

    /// <summary>Closes the engine and starts it again on the same database.</summary>
    internal async Task Restart()
    {
        await Shutdown();
        await Open();
        foreach (var def in await Db.Pairs.ListAsync(context.Ct))
            RestartLoop(Pairs[def.Id], def);
    }

    internal async Task Remove(string id)
    {
        await StopPair(id);
        Volume.Detach(id);
        await Db.Pairs.RemoveAsync(id, context.Ct);
        Pairs.Remove(id);
    }

    internal async Task LoseCursor(RunningPair p)
    {
        await StopPair(p.Def.Id);
        Volume.Detach(p.Def.Id);
        await p.Loop.ForgetLocalCursorAsync(context.Ct);
    }

    private async Task Open()
    {
        Db = await Db.OpenAsync(DatabaseFile, context.Ct, context.Clock, context.Pc.Files);
        stop = CancellationTokenSource.CreateLinkedTokenSource(context.Ct);
        Volume = context.Pc.Observe(Db.Observed, new CaseLog(trace: context.OnlineOnly));
        feed = Volume.RunAsync(stop.Token);
    }

    private void Start(RunningPair p)
    {
        var token = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        running.Add(p.Def.Id, (token, p.Loop.RunAsync(token.Token)));
    }

    private async Task StopPair(string id)
    {
        var x = running[id];
        running.Remove(id);
        x.Stop.Cancel();
        try
        {
            await Within($"pair {id} stopped", x.Task.WaitAsync);
        }
        catch (OperationCanceledException) when (x.Stop.IsCancellationRequested)
        {
        }
        finally
        {
            x.Stop.Dispose();
        }
    }

    internal async Task Shutdown()
    {
        if (Db == null)
            return;
        stop.Cancel();
        try
        {
            foreach (var id in running.Keys.ToArray())
                await StopPair(id);
            try
            {
                await Within("the observer stopped", feed.WaitAsync);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
        }
        finally
        {
            context.Pc.Disconnect();
            if (Volume != null) await Within("the observer closed", Volume.DisposeAsync().AsTask().WaitAsync);
            await Within("the database closed", Db.DisposeAsync().AsTask().WaitAsync);
            stop.Dispose();
            Db = null!;
        }
    }

    private PairLoop CreateLoop(PairDef def, FakeDropbox account, CaseLog log)
    {
        if (context.OnlineOnly) return context.Pc.OnlineLoop(def, Db, Volume, account, log);
        var unread = context.Row.Expected.SingleOrDefault(e => e.Pair == def.Id)?.BasedWithoutNeedHash;
        return new(def, Db, Volume, context.Pc.Files, _ => new((account, account)), SettingsParser.Load(), log, context.Clock) {
            ActivityChanged = unread is not { Count: > 0 } ? null : () => {
                if (PairActivitySlot.Current.Value?.Operation is { Kind: PairActivityKind.ReadFile, ReadSide: Side.Local, ReadPath: {} path } && unread.Contains(path))
                    log.SourceRead = path;
            }
        };
    }

    private void RestartLoop(RunningPair p, PairDef def)
    {
        var next = p with
        {
            Def = def,
            Loop = CreateLoop(def, p.Account, p.Log)
        };
        Pairs[def.Id] = next;
        Start(next);
    }

    internal async Task Add(PairStart start, Action<RunningPair> started)
    {
        var root = context.Row.World == WorldKind.Nested && Pairs.Count > 0 ? PathNames.Child(parent, "Child") : parent;
        var remote = "/" + PathNames.Name(root);
        Directory.CreateDirectory(context.Pc.At(root));
        var account = new FakeDropbox(context.Clock)
        {
            ChildrenFirstTombstones = context.Row.ChildrenFirstTombstones,
            ContinuationLatency = context.Row.ContinuationLatency,
            UploadBatchMaximum = context.Row.TurnSize ?? Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch),
            Clock = start.Clock
        };
        account.User.CreateFolder(remote);
        foreach (var e in start.RemoteTree)
        {
            World.ChangeRemote(account.User, remote, new(start.Pair, Side.Remote, e.Bytes is null ? StimulusKind.CreateFolder : StimulusKind.CreateFile, e.Path, Bytes: e.Bytes, Modified: e.Modified));
            if (e.Access == EntryAccess.Unreadable)
                account.SeedUnreadable(PathNames.RootedDropboxPath(remote, e.Path));
        }

        foreach (var (path, record) in start.Deletions)
            account.SeedDeletion(PathNames.RootedDropboxPath(remote, path), record);
        var (roots, _) = await SyncShark.Host.Host.ReadRootsAsync(context.Pc.Files, context.Pc.At(root), remote, account, context.Ct);
        var def = new PairDef(start.Pair, start.Pair, context.Pc.At(root), remote, account.Provider, start.Pair, (start.Rules ?? new([], [])) is var r && start.FirstSyncDone ? r : r with { FirstSyncs = [new("", start.Policy, OneSidePolicy.RespectDeletes)] }, roots, null);
        context.Clock.AdvanceSave();
        await Db.Pairs.AddAsync(def, context.Ct);
        if (start.BaseRows is { } rows)
            foreach (var (path, basis) in rows)
            {
                var previousLocal = new LocalFacts(basis.IsFolder, context.Pc.FileId(context.Pc.At(PathNames.Child(root, path))), basis.LocalSize ?? 0, basis.LocalMtimeTicks ?? 0);
                var remoteFacts = basis.RemoteHash == null ? null : (await account.ReadOneAsync(PathNames.RootedDropboxPath(remote, path), context.Ct)).Facts! with
                {
                    IsFolder = basis.IsFolder, Rev = basis.RemoteRev, Hash = basis.RemoteHash, Size = basis.RemoteSize!.Value, Modified = basis.RemoteModified!.Value
                };
                var item = new ItemRow(PathNames.Key(path), path, null, null, null, null, null, 0, null);
                await Db.Base.RecordAsync(def.Id, [new(item, RecordKind.Synced, previousLocal, remoteFacts, null, null, 0)], context.Ct);
            }
        var log = new CaseLog(context.Row.Expected.SingleOrDefault(e => e.Pair == def.Id), context.OnlineOnly, Volume.WalksEveryStart);
        var loop = CreateLoop(def, account, log);
        var p = new RunningPair(def, root, account, loop, log, new());
        Pairs.Add(def.Id, p);
        started(p);
        Start(p);
    }

    // Every wait of the driver ends at the shared limit and names the case.
    internal Task Within(string awaited, Func<CancellationToken, Task> wait, string detail = "") =>
        Check.Within($"{context.Row.Id}, seed {context.Seed}: {awaited}", wait, context.Ct, () => string.Join(" | ",
            Pairs.Values.Select(p => $"{p.Def.Id}: phase={p.Loop.Status.Phase} remoteHead={p.Account.HeadCursor(p.Def.RemoteRoot)}").Append(detail)));

    // Fails with the loop's own error if one stopped; otherwise lets the engine run.
    internal async Task Progress(bool timers)
    {
        foreach (var t in Tasks.Where(t => t.IsFaulted))
            await t;
        if (timers) context.Clock.AdvanceToNextTimer();
        await Task.Yield();
    }
}
