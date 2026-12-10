using SyncShark.Core.Act;
using SyncShark.Dropbox;
using SyncShark.Host;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Store;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

public sealed partial class World
{
    // One case run: its database, observer, pair loops and armed faults, from setup to the end assertions.
    private sealed partial class Session(CaseRow row, IDeviceFixture pc, FakeTimeProvider clock, CancellationToken ct)
    {
        private const string parent = "Parent";
        private string DatabaseFile => pc.At("fixture.sqlite");

        private SyncRoot? registration;
        internal void UnregisterFixture()
        {
            if (registration != null && SyncRoot.Binding(pairs.Values.Single().Def) == true) registration.Unregister();
        }
        private Db db = null!;
        private ILocalObserver volume = null!;
        private CancellationTokenSource stop = null!;
        private readonly Dictionary<string, Pair> pairs = [];
        private readonly Dictionary<string, (CancellationTokenSource Stop, Task Task)> running = [];
        private readonly Dictionary<string, (Fault Fault, string? Path)> localFaults = [];
        private readonly Dictionary<(string, Fault), TaskCompletionSource> crashes = [];
        private readonly Dictionary<string, string> kills = [];
        private Exception? downloadEditError;
        private Task feed = Task.CompletedTask;
        private IEnumerable<Task> Tasks => running.Values.Select(x => x.Task).Append(feed);

        private async Task Open()
        {
            db = await Db.OpenAsync(DatabaseFile, ct, clock, pc.Files);
            stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            volume = pc.Observe(db.Observed, new Log(trace: row.Random?.Family == RandomFamily.OnlineOnly));
            feed = volume.RunAsync(stop.Token);
        }

        private void Start(Pair p)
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
                await x.Task;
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
            if (db == null)
                return;
            stop.Cancel();
            try
            {
                foreach (var id in running.Keys.ToArray())
                    await StopPair(id);
                try
                {
                    await feed;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                }
            }
            finally
            {
                registration?.Disconnect();
                if (volume != null) await volume.DisposeAsync();
                await db.DisposeAsync();
                stop.Dispose();
                db = null!;
            }
        }

        internal async Task Run()
        {
            Directory.CreateDirectory(pc.At(parent));
            foreach (var e in row.Setup.PcTree)
                pc.Seed(parent, e);
            await Open();
            foreach (var config in row.Setup.Pairs)
                await Add(config);
            if (row.Setup.Pairs.Any(s => s.BaseRows is null))
                await Settle();
            if (row.TurnSize != null) foreach (var p in pairs.Values) p.Log.ResetBatch();
            foreach (var s in row.Steps)
            {
                if (row.Random?.Family == RandomFamily.OnlineOnly && s is Stimulus action)
                    Console.WriteLine($"{row.Id}: {action.Side} {action.Operation} {action.Path}");
                await Step(s);
            }
            await Settle();
            Check.Require(localFaults.Count == 0 && kills.Count == 0 && pairs.Values.All(p => p.Account.Faults.PendingCount == 0 && p.Account.DuringDownload == null), "A scripted fault never fired");
            if (downloadEditError != null) throw new InvalidOperationException("Scripted download edit failed", downloadEditError);
            await AssertEnd();
        }

        private async Task Reopen(Pair p, Restart r)
        {
            if (kills.Remove(p.Def.Id, out var killed))
            {
                // Timers run until the download starts; after it no retry may run before the recycle the kill waits for.
                while (p.Account.DuringDownload != null || File.Exists(killed))
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (var t in Tasks.Where(t => t.IsFaulted))
                        await t;
                    if (p.Account.DuringDownload != null) clock.AdvanceToNextTimer();
                    await Task.Yield();
                }
                stop.Cancel();
                // A killed process records nothing more: whatever its refused install threw dies with it.
                foreach (var x in running.Values) { try { await x.Task; } catch (Exception) { } x.Stop.Dispose(); }
                running.Clear();
                await Shutdown();
                pc.Unblock(Path.GetDirectoryName(killed)!);
            }
            if (r.Kind == RestartKind.CrashAfterMember)
            {
                var fired = crashes[(p.Def.Id, r.AtMember!)].Task;
                while (!fired.IsCompleted)
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (var t in Tasks.Where(t => t.IsFaulted))
                        await t;
                    clock.AdvanceToNextTimer();
                    await Task.Yield();
                }

                await fired;
            }

            await Shutdown();
            if (r.Kind == RestartKind.LoseCursor)
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabaseFile, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
                await connection.OpenAsync(ct);
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "DELETE FROM cursor WHERE pair_id=$id";
                cmd.Parameters.AddWithValue("$id", p.Def.Id);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await Open();
            foreach (var def in await db.Pairs.ListAsync(ct))
                RestartLoop(pairs[def.Id], def);
        }

        private PairLoop CreateLoop(PairDef def, FakeDropbox account, Log log)
        {
            if (row.Random?.Family != RandomFamily.OnlineOnly)
                return new(def, db, volume, pc.Files, () => (account, account), SettingsParser.Load(), log, clock);
            Check.Require(SyncRoot.Eligible(def.Id, SyncRoot.Paths([def])), "Online-only fixture needs a fixed NTFS volume");
            var root = registration = new SyncRoot(def, log);
            return root.Entry = new(def, db, volume, pc.Files, () => (account, account), SettingsParser.Load(), log, clock,
                () => root.State(true), root.SetBound);
        }

        private void RestartLoop(Pair p, PairDef def)
        {
            var next = p with
            {
                Def = def,
                Loop = CreateLoop(def, p.Account, p.Log)
            };
            pairs[def.Id] = next;
            Start(next);
        }

        async Task Add(PairStart start)
        {
            var root = row.World == WorldKind.Nested && pairs.Count > 0 ? PathNames.Child(parent, "Child") : parent;
            var remote = "/" + PathNames.Name(root);
            Directory.CreateDirectory(pc.At(root));
            var account = new FakeDropbox(clock)
            {
                ChildrenFirstTombstones = row.ChildrenFirstTombstones,
                ContinuationLatency = row.ContinuationLatency,
                UploadBatchMaximum = row.TurnSize ?? Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch),
                Clock = start.Clock
            };
            account.User.CreateFolder(remote);
            foreach (var e in start.RemoteTree)
            {
                ChangeRemote(account.User, remote, new(start.Pair, Side.Remote, e.Bytes is null ? StimulusKind.CreateFolder : StimulusKind.CreateFile, e.Path, Bytes: e.Bytes, Modified: e.Modified));
                if (e.Access == EntryAccess.Unreadable)
                    account.SeedUnreadable(PathNames.RootedDropboxPath(remote, e.Path));
            }

            foreach (var (path, record) in start.Deletions)
                account.SeedDeletion(PathNames.RootedDropboxPath(remote, path), record);
            var roots = await SyncShark.Host.Host.ReadRootsAsync(pc.Files, pc.At(root), remote, account, ct);
            var def = new PairDef(start.Pair, start.Pair, pc.At(root), remote, account.Provider, start.Pair, (start.Rules ?? new([], [])) is var r && start.FirstSyncDone ? r : r with { FirstSyncs = [new("", start.Policy, OneSidePolicy.RespectDeletes)] }, roots, null);
            await db.Pairs.AddAsync(def, ct);
            if (start.BaseRows is { } rows)
                foreach (var (path, basis) in rows)
                {
                    var previousLocal = new LocalFacts(basis.IsFolder, pc.FileId(pc.At(PathNames.Child(root, path))), basis.LocalSize ?? 0, basis.LocalMtimeTicks ?? 0);
                    var remoteFacts = basis.RemoteHash == null ? null : (await account.ReadOneAsync(PathNames.RootedDropboxPath(remote, path), ct)).Facts! with
                    {
                        IsFolder = basis.IsFolder, Rev = basis.RemoteRev, Hash = basis.RemoteHash, Size = basis.RemoteSize!.Value, Modified = basis.RemoteModified!.Value
                    };
                    var item = new ItemRow(PathNames.Key(path), path, null, null, null, null, null, 0, null);
                    await db.Base.RecordAsync(def.Id, [new(item, RecordKind.Synced, previousLocal, remoteFacts, null, null, 0)], ct);
                }
            var log = new Log(row.TurnSize == null ? null : row.Expected.SingleOrDefault(e => e.Pair == def.Id), row.Random?.Family == RandomFamily.OnlineOnly, volume.WalksEveryStart);
            var loop = CreateLoop(def, account, log);
            var p = new Pair(def, root, account, loop, log, new());
            pairs.Add(def.Id, p);
            p.Ledger.Observe(Entries(p));
            Start(p);
        }
    }
}
