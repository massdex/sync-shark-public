using SyncShark.Core.Act;
using SyncShark.Dropbox;
using SyncShark.Host;
using SyncShark.Core.Tests.LocalFeed;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Store;
using SyncShark.Core.Loop;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

public enum WorldKind { Single, Nested, IdenticalRoots }
public enum EndState { Converged, Failing }
public enum RestartKind { Clean, CrashAfterMember, LoseCursor }
public enum EntryAccess { Normal, Unreadable, ReparseLink, Placeholder }
public enum RandomFamily { Conflicts, FirstSync, Moves, FolderDeletes, Exclusions, FaultsAndRestarts, Churn, OverlappingPairs, OnlineOnly }
public enum StimulusKind
{
    CreateFile, CreateFolder, Edit, EditKeepingSizeAndTime, Move, RenameCase, Delete,
    ReplaceFileWithFolder, ReplaceFolderWithFile, HardLink, OpenInUse, CloseInUse,
    AddExclusion, RemoveExclusion, SetIgnores, Repair, Retry, ReplaceRoot, RestoreRoot,
    AcceptRootsKeep, AcceptRootsFirstSync, SafeSave, CreateReparseLink, CreatePlaceholder, FreeSpace, KeepOnPc, OpenFile, Reset, RegistrationLoss
}

/// <summary>Path retains the actual spelling. Null bytes denote a directory; an empty array denotes an empty file.</summary>
public sealed record TreeEntry(string Path, byte[]? Bytes, DateTimeOffset? Modified = null,
    EntryAccess Access = EntryAccess.Normal, string? LinkTarget = null);
/// <summary>Without seeded base rows, run a setup settle. Explicitly seeded rows take their file IDs from the world's PC.
/// Clock null means unmeasured; otherwise its offset and uncertainty determine whether the deletion time proves order.</summary>
public sealed record PairStart(string Pair, IReadOnlyList<TreeEntry> RemoteTree,
    IReadOnlyDictionary<string, BaseFacts>? BaseRows, IReadOnlyDictionary<string, DeletionRecord> Deletions,
    FirstRunPolicy Policy = FirstRunPolicy.NewestWins, bool FirstSyncDone = false, PairRules? Rules = null,
    (TimeSpan Offset, TimeSpan Uncertainty)? Clock = null);
public sealed record StartState(IReadOnlyList<TreeEntry> PcTree, IReadOnlyList<PairStart> Pairs);

public abstract record CaseStep(string Pair, bool Settle);
public sealed record Stimulus(string Pair, Side Side, StimulusKind Operation, string Path,
    string? Target = null, byte[]? Bytes = null, DateTimeOffset? Modified = null, bool Settle = false) : CaseStep(Pair, Settle);
/// <summary>Create an NTFS directory junction on the PC, not a symbolic link.</summary>
public sealed record CreateJunction(string Pair, string Path, string Target, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record InjectFault(string Pair, Fakes.Fault Fault, bool Settle = false, Stimulus? OnFire = null) : CaseStep(Pair, Settle);
public sealed record DuringDownload(Stimulus Edit) : CaseStep(Edit.Pair, false);
public sealed record BeforeRemoteMove(string Pair, string Child) : CaseStep(Pair, false);
public sealed record Restart(string Pair, RestartKind Kind, Fakes.Fault? AtMember = null, bool Settle = false) : CaseStep(Pair, Settle);

public sealed record ExpectedEffect(Side Side, Op Operation, string Path, string? Target = null);
public sealed record ExpectedNotice(string? Path, TextKey Cause);
public sealed record ExpectedPair(string Pair, EndState State, IReadOnlyList<TreeEntry> PcTree,
    IReadOnlyList<TreeEntry> RemoteTree, IReadOnlyList<ExpectedEffect> Effects,
    IReadOnlyList<ExpectedNotice> Notices, IReadOnlyList<string> RepairOnly, TextKey? PairError = null,
    IReadOnlyList<string>? SameStamp = null, IReadOnlyList<string>? BasedWithoutNeedHash = null);
/// <summary>Offsets are relative to the configured cutoff at trim time, not hard-coded retention days.</summary>
public sealed record BinEntry(TreeEntry Entry, TimeSpan CreationOffsetFromCutoff);
public sealed record TrimBin(string Pair, IReadOnlyList<BinEntry> Entries, IReadOnlyList<string> ExpectedSurvivors,
    bool Settle = false) : CaseStep(Pair, Settle);
public sealed record AddPair(string Pair, PairStart Configuration, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record RemovePair(string Pair, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record FamilyRun(RandomFamily Family, IReadOnlyList<int> Seeds);
public sealed record CaseRow(string Id, WorldKind World, StartState Setup, IReadOnlyList<CaseStep> Steps,
    IReadOnlyList<ExpectedPair> Expected, string? DroppedReason = null, bool RemovableVolumeOnly = false, FamilyRun? Random = null, int? TurnSize = null, bool CheckNotices = true);

public sealed class World(WorldKind kind, int seed)
{
    private sealed class Log(ExpectedPair? expected = null, bool trace = false) : ILog
    {
        internal BatchEvidence? Batch = expected == null ? null : new(expected);
        internal void ResetBatch() { if (expected != null) Volatile.Write(ref Batch, new(expected)); }
        private long count;
        internal long Count => Interlocked.Read(ref count);
        private string? lastFailure;
        public void Line(string text)
        {
            Volatile.Read(ref Batch)?.Observe(text);
            var sequence = Interlocked.Increment(ref count);
            if (!trace) return;
            // A looping action still leaves evidence without flooding CI or storing its history.
            var failure = text.StartsWith("Wait" + LogLine.FieldSeparator, StringComparison.Ordinal) ||
                text.StartsWith("Failed" + LogLine.FieldSeparator, StringComparison.Ordinal);
            if ((failure && Interlocked.Exchange(ref lastFailure, text) != text) || System.Numerics.BitOperations.IsPow2(sequence))
                Console.WriteLine($"event {sequence}: {text}");
        }
    }

    // Keep only what the row asserts: the expected effects plus one excess, matched notices and a repair flag.
    private sealed class BatchEvidence(ExpectedPair expected)
    {
        internal readonly List<(string, string, string, string)> Effects = [];
        internal readonly HashSet<ExpectedNotice> Notices = [];
        internal bool Repaired;
        internal void Observe(string line)
        {
            var parts = line.Split(LogLine.FieldSeparator);
            lock (this) {
                if (parts[0] == "Stage" && parts[1] == nameof(TextKey.StageRepair)) Repaired = true;
                if (parts[0] != "Effect") return;
                if (expected.Effects.Count != 0 && Effects.Count <= expected.Effects.Count) Effects.Add((parts[1], parts[2], parts[4], MoveOperation.IsMove(parts[1]) ? parts[3] : ""));
                foreach (var notice in expected.Notices)
                    if (notice.Path == parts[2] && parts[3] == notice.Cause.ToString()) Notices.Add(notice);
            }
        }
    }

    private sealed record Pair(PairDef Def, string Root, FakeDropbox Account, PairLoop Loop, Log Log, VersionLedger Ledger);
    internal static void ChangeRemote(FakeDropboxUser user, string root, Stimulus s)
    {
        var p = PathNames.RootedDropboxPath(root, s.Path);
        switch (s.Operation)
        {
            case StimulusKind.ReplaceFileWithFolder:
                user.Delete(p);
                goto case StimulusKind.CreateFolder;
            case StimulusKind.CreateFolder:
                user.CreateFolder(p);
                break;
            case StimulusKind.ReplaceFolderWithFile:
                user.Account.ReplaceFolder(p,s.Bytes!,s.Modified?.ToUnixTimeSeconds()); break;
            case StimulusKind.CreateFile:
                user.Create(p, s.Bytes!, s.Modified?.ToUnixTimeSeconds());
                break;
            case StimulusKind.Edit:
                user.Edit(p, s.Bytes!, s.Modified?.ToUnixTimeSeconds());
                break;
            case StimulusKind.Move:
            case StimulusKind.RenameCase:
                user.Move(p, PathNames.RootedDropboxPath(root, PathNames.NormalizeRelative(s.Target!)));
                break;
            case StimulusKind.Delete:
                user.Delete(p);
                break;
            default:
                throw new InvalidDataException($"Not a remote operation: {s.Operation}");
        }
    }

    public async Task RunAsync(CaseRow row, CancellationToken ct)
    {
        Console.WriteLine($"case {row.Id}, seed {seed}");
        if (row.DroppedReason != null)
        {
            Console.WriteLine(row.DroppedReason);
            return;
        }

        Check.Require(row.World == kind, row.Id);
        if (row.Random is { } family)
        {
            foreach (var chosen in family.Seeds.DefaultIfEmpty(seed))
            {
                Console.WriteLine($"family {family.Family}, seed {chosen}");
                await RunOne(ConvergenceChecks.Generate(row, family.Family, chosen), ct);
            }
        }
        else
            await RunOne(row, ct);
    }

    private static async Task RunOne(CaseRow row, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        using var pc = new PcUser(clock);
        if (row.RemovableVolumeOnly && new DriveInfo(Path.GetPathRoot(pc.Root)!).DriveType != DriveType.Removable)
        {
            Console.WriteLine($"SKIPPED {row.Id}: requires removable storage");
            return;
        }

        if (row.Random?.Family == RandomFamily.OnlineOnly && !PlaceholdersChecks.RegistrationAvailable(pc.Root, row.Id)) return;
        var execution = new Session(row, pc, clock, ct);
        try
        {
            await execution.Run();
        }
        finally
        {
            try { await execution.Shutdown(); } finally { execution.UnregisterFixture(); }
        }
    }

    private sealed class Session(CaseRow row, PcUser pc, FakeTimeProvider clock, CancellationToken ct)
    {
        private const string parent = "Parent";
        private string DatabaseFile => pc.At("fixture.sqlite");

        private SyncRoot? registration;
        internal void UnregisterFixture()
        {
            if (registration != null && SyncRoot.Binding(pairs.Values.Single().Def) == true) registration.Unregister();
        }
        private Db db = null!;
        private VolumeFeed volume = null!;
        private CancellationTokenSource stop = null!;
        private readonly Dictionary<string, Pair> pairs = [];
        private readonly Dictionary<string, (CancellationTokenSource Stop, Task Task)> running = [];
        private readonly Dictionary<string, (Fault Fault, string? Path)> localFaults = [];
        private readonly Dictionary<(string, Fault), TaskCompletionSource> crashes = [];
        private Exception? downloadEditError;
        private Task feed = Task.CompletedTask;
        private IEnumerable<Task> Tasks => running.Values.Select(x => x.Task).Append(feed);

        private async Task Open()
        {
            db = await Db.OpenAsync(DatabaseFile, ct, clock);
            stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            volume = new VolumeFeed(Path.GetPathRoot(pc.Root)!, db.Observed, new Log(trace: row.Random?.Family == RandomFamily.OnlineOnly));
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
            Check.Require(localFaults.Count == 0 && pairs.Values.All(p => p.Account.Faults.PendingCount == 0 && p.Account.DuringDownload == null), "A scripted fault never fired");
            if (downloadEditError != null) throw new InvalidOperationException("Scripted download edit failed", downloadEditError);
            await AssertEnd();
        }

        private async Task Step(CaseStep s)
        {
            ct.ThrowIfCancellationRequested();
            if (s is AddPair a)
                await Add(a.Configuration);
            else
            {
                var p = pairs[s.Pair];
                switch (s)
                {
                    case DuringDownload change:
                        p.Account.DuringDownload = () => {
                            p.Account.DuringDownload = null;
                            // A settle snapshot holding a descendant open can prevent a Windows directory rename.
                            lock (pc) {
                                try { Race(p, change.Edit); }
                                catch (Exception error) { downloadEditError = error; throw; }
                            }
                        };
                        break;
                    case BeforeRemoteMove move:
                        p.Account.BeforeMove = _ => { p.Account.BeforeMove = null; p.Account.User.Delete(PathNames.RootedDropboxPath(p.Def.RemoteRoot, move.Child)); };
                        break;
                    case CreateJunction junction:
                        pc.Junction(p.Root, junction.Path, junction.Target);
                        break;
                    case InjectFault f:
                        Arm(p, f);
                        break;
                    case Restart r:
                        await Reopen(p, r);
                        break;
                    case RemovePair:
                        await StopPair(s.Pair);
                        volume.Detach(s.Pair);
                        await db.Pairs.RemoveAsync(s.Pair, ct);
                        pairs.Remove(s.Pair);
                        break;
                    case TrimBin t:
                        await RecycleBinReader.CheckTrim(pc, clock, t, ct);
                        break;
                    case Stimulus { Operation: StimulusKind.FreeSpace or StimulusKind.KeepOnPc } x:
                        p.Loop.Pin(x.Path, x.Operation == StimulusKind.KeepOnPc);
                        break;
                    case Stimulus { Operation: StimulusKind.OpenFile } x:
                        var pointer = pc.At(PathNames.Child(p.Root, x.Path));
                        Check.Require(LocalFacts.IsOnlineOnlyAttributes(File.GetAttributes(pointer)), "Expected a cold open: " + x.Path);
                        var opened = await File.ReadAllBytesAsync(pointer, ct);
                        Check.Require(opened.AsSpan().SequenceEqual(x.Bytes!), "Open returned wrong version: " + x.Path);
                        break;
                    case Stimulus { Operation: StimulusKind.RegistrationLoss } x:
                        var missing = PathNames.Child(p.Root, x.Path);
                        await Shutdown();
                        Check.Require(File.Exists(pc.At(missing)), "Pointer missing before unregister: " + x.Path);
                        registration!.Unregister();
                        Check.Require(!File.Exists(pc.At(missing)), "Unregister did not drop the unopened pointer: " + x.Path);
                        await Reopen(p, new Restart(s.Pair, RestartKind.Clean));
                        break;
                    case Stimulus { Operation: StimulusKind.Reset }:
                        // Exercise Host's first-sync command, not the store-only root fixture below.
                        await Shutdown();
                        var host = new SyncShark.Host.Host(_ => (p.Account, p.Account));
                        host.Attach(await Db.OpenAsync(DatabaseFile, ct, clock), null, DatabaseFile, pc.Root, () => { });
                        try {
                            await host.Pause(null, true, ct);
                            await host.Root(p.Def, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), await host.ReadRoots(p.Def,ct), ct);
                        } finally { await host.StopAsync(CancellationToken.None); }
                        await Reopen(p, new Restart(s.Pair, RestartKind.Clean));
                        break;
                    case Stimulus x when x.Operation is StimulusKind.ReplaceRoot or StimulusKind.RestoreRoot or StimulusKind.AcceptRootsKeep or StimulusKind.AcceptRootsFirstSync:
                        await RootChange(p, x);
                        break;
                    case Stimulus { Operation: StimulusKind.Repair } x:
                        p.Loop.RequestRepair(string.IsNullOrEmpty(x.Path) ? null : x.Path);
                        break;
                    case Stimulus { Operation: StimulusKind.Retry } x:
                        await db.Pairs.RetryAsync(s.Pair, x.Path, ct);
                        break;
                    case Stimulus x when x.Operation is StimulusKind.AddExclusion or StimulusKind.RemoveExclusion or StimulusKind.SetIgnores:
                        var rules = (await db.Pairs.ListAsync(ct)).Single(d => d.Id == s.Pair).Rules;
                        var exclusion = new Exclusion(x.Path, Kept.Both, clock.GetUtcNow());
                        rules = x.Operation switch
                        {
                            StimulusKind.AddExclusion => rules with
                            {
                                Exclusions = [..rules.Exclusions, exclusion]
                            },
                            StimulusKind.RemoveExclusion => rules with
                            {
                                Exclusions = rules.Exclusions.Where(e => !PathNames.Same(e.Path, x.Path)).ToArray(),
                                FirstSyncs = [..rules.FirstSyncs, new(x.Path, FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, rules.Exclusions.FirstOrDefault(e => PathNames.Same(e.Path, x.Path))?.Since)]
                            },
                            _ => rules with
                            {
                                Ignores = IgnoreRule.ParseForEdit(x.Target ?? x.Path)
                            }
                        };
                        await p.Loop.UpdateRulesAsync(rules, x.Operation == StimulusKind.SetIgnores ? string.Empty : PathNames.Key(x.Path), ct);
                        break;
                    case Stimulus x:
                        var removes = x.Operation is StimulusKind.Delete or StimulusKind.Edit or StimulusKind.EditKeepingSizeAndTime or StimulusKind.SafeSave or StimulusKind.ReplaceFileWithFolder or StimulusKind.ReplaceFolderWithFile;
                        var before = removes ? SideEntries(p, x.Side) : [];
                        bool Affected(TreeEntry e) => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), PathNames.Key(x.Path));
                        var untouched = removes ? before.Where(e=>!Affected(e)).Concat(SideEntries(p,x.Side==Side.Local ? Side.Remote : Side.Local)).ToArray() : [];
                        if (x.Side == Side.Remote)
                            BlockNext(p, x.Path);
                        if (row.Random != null && x is { Side: Side.Local, Operation: StimulusKind.Edit, Modified: null })
                        {
                            // A normal generated edit advances a provider-visible second; same-stamp edits have their own stimulus.
                            var tick = Task.Delay(TimeSpan.FromSeconds(1), clock, ct);
                            while (!tick.IsCompleted) clock.AdvanceToNextTimer();
                        }
                        Apply(p, x);
                        if (x.Side == Side.Local)
                            BlockNext(p, x.Path);
                        if (removes)
                            p.Ledger.UserRemoved(before.Where(Affected), untouched);
                        if (x.Bytes != null)
                            p.Ledger.Observe([new(x.Path, x.Bytes)]);
                        break;
                    default:
                        throw new NotSupportedException(s.GetType().Name);
                }
            }

            if (s.Settle)
                await Settle();
            if (s is Stimulus { Operation: StimulusKind.FreeSpace or StimulusKind.KeepOnPc or StimulusKind.RegistrationLoss or StimulusKind.Reset } action) {
                var path = PathNames.Child(pairs[s.Pair].Root, action.Path);
                var full = pc.At(path);
                var bits = File.GetAttributes(full);
                bool cold = action.Operation is StimulusKind.FreeSpace or StimulusKind.RegistrationLoss;
                using var handle = LocalNative.Open(full, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
                if (!(File.Exists(full) && LocalFacts.IsOnlineOnlyAttributes(bits) == cold && (!cold || CloudFiles.CfGetPlaceholderInfo(handle).Version != null)))
                {
                    // Residency trace: what Windows reports for the file, what the store recorded, and where the loop is.
                    var info = CloudFiles.CfGetPlaceholderInfo(handle); var row = db.Pairs.Find(s.Pair, PathNames.Key(action.Path));
                    throw new InvalidDataException($"{action.Operation}: wrong residency at {path}; attributes=0x{(int)bits:X8} placeholder={info.Version?.Rev ?? "none"} resident={info.Item2} " +
                        $"row local={row?.Local} base={row?.Base?.RemoteRev} error={row?.LastError} tries={row?.Tries} phase={pairs[s.Pair].Loop.Status.Phase}");
                }
            }
        }

        private void Arm(Pair p, InjectFault f)
        {
            var key = f.Fault;
            if (key.Kind is FaultKind.AccessDenied or FaultKind.FileInUse)
            {
                Check.Require(key.Member == 0 && key.Occurrence == 1, "Local faults target the next file operation");
                localFaults.Add(p.Def.Id, (key, null));
                return;
            }

            if (key.Kind == FaultKind.Changed)
                p.Account.RacingEdit = path =>
                {
                    p.Account.RacingEdit = null;
                    if (f.OnFire is { } edit)
                        Race(p, edit);
                    else
                    {
                        var rel = PathNames.RelativeUnderDropboxRoot(p.Def.RemoteRoot, path) ?? throw new InvalidDataException(path);
                        var target = TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree;
                        if (target.Any(e => PathNames.Same(e.Path, rel) && e.Bytes == null))
                            rel = PathNames.Child(rel, "concurrent");
                        var op = target.Any(e => PathNames.Same(e.Path, rel)) ? StimulusKind.Edit : StimulusKind.CreateFile;
                        Race(p, new(p.Def.Id, Side.Remote, op, rel, Bytes: System.Text.Encoding.UTF8.GetBytes("racing:" + path + ":" + key.Occurrence)));
                    }
                };
            if (key.Kind == FaultKind.LostAfterWrite)
            {
                bool crash = row.Steps.OfType<Restart>().Any(r => r.Pair == p.Def.Id && r.Kind == RestartKind.CrashAfterMember && r.AtMember == key);
                if (crash)
                    crashes[(p.Def.Id, key)] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                p.Account.AfterLostWrite = actual =>
                {
                    if (actual != key)
                        return;
                    p.Account.AfterLostWrite = null;
                    if (f.OnFire is { } edit)
                        Race(p, edit);
                    if (crash)
                    {
                        stop.Cancel();
                        crashes[(p.Def.Id, key)].TrySetResult();
                    }
                };
            }

            p.Account.Faults.Add(key);
        }

        private void Race(Pair p, Stimulus edit)
        {
            Apply(p, edit);
            if (edit.Bytes != null)
                p.Ledger.Observe([new(edit.Path, edit.Bytes)]);
        }

        private void BlockNext(Pair p, string path)
        {
            if (localFaults.TryGetValue(p.Def.Id, out var fault) && fault.Path == null)
            {
                pc.Block(pc.At(PathNames.Child(p.Root, path)), fault.Fault);
                localFaults[p.Def.Id] = (fault.Fault, path);
            }
        }

        private void Heal(Pair p)
        {
            if (!localFaults.TryGetValue(p.Def.Id, out var fault) || fault.Path == null) return;
            pc.Unblock(pc.At(PathNames.Child(p.Root, fault.Path)));
            localFaults.Remove(p.Def.Id);
            p.Loop.RequestRepair();
        }

        private async Task Reopen(Pair p, Restart r)
        {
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
                return new(def, db, volume, new LocalWrites(), () => (account, account), SettingsParser.Load(), log, clock);
            Check.Require(SyncRoot.Eligible(def.Id, SyncRoot.Paths([def])), "Online-only fixture needs a fixed NTFS volume");
            var root = registration = new SyncRoot(def, log);
            return root.Entry = new(def, db, volume, new LocalWrites(), () => (account, account), SettingsParser.Load(), log, clock,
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

        private async Task RootChange(Pair p, Stimulus x)
        {
            if (x.Operation is StimulusKind.AcceptRootsKeep or StimulusKind.AcceptRootsFirstSync)
            {
                await StopPair(p.Def.Id);
                var ids = await SyncShark.Host.Host.ReadRootsAsync(new SyncShark.Core.Act.LocalWrites(), p.Def.LocalRoot, p.Def.RemoteRoot, p.Account, ct);
                await db.Pairs.AcceptRootsAsync(p.Def.Id, p.Def.ConnectionId, ids, x.Operation == StimulusKind.AcceptRootsKeep ? null : new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), ct);
                RestartLoop(p, (await db.Pairs.ListAsync(ct)).Single(d => d.Id == p.Def.Id));
                if (x.Operation == StimulusKind.AcceptRootsKeep)
                    pairs[p.Def.Id].Loop.RequestRepair();
                return;
            }

            var restore = x.Operation == StimulusKind.RestoreRoot;
            if (x.Side == Side.Remote)
            {
                var root = p.Def.RemoteRoot;
                var saved = root + "-original";
                if (restore)
                {
                    p.Account.User.Delete(root);
                    p.Account.User.Move(saved, root);
                }
                else
                {
                    p.Account.User.Move(root, saved);
                    p.Account.User.CreateFolder(root);
                }
            }
            else
            {
                var root = p.Def.LocalRoot;
                var saved = pc.At(p.Root + "-original");
                if (restore)
                {
                    Directory.Move(root, pc.At(p.Root + "-replacement"));
                    Directory.Move(saved, root);
                }
                else
                {
                    Directory.Move(root, saved);
                    Directory.CreateDirectory(root);
                }
            }

            p.Loop.RequestRepair();
        }

        private async Task AssertEnd()
        {
            foreach (var e in row.Expected)
            {
                var p = pairs[e.Pair];
                var def = (await db.Pairs.ListAsync(ct)).Single(d => d.Id == e.Pair);
                var local = TreeCompare.Local(def.LocalRoot).ToList();
                var remote = TreeCompare.Remote(p.Account, def.RemoteRoot).Tree;
                TreeCompare.Equal(e.PcTree, local, e.Pair + ": WRONG-OUTCOME PC");
                TreeCompare.Equal(e.RemoteTree, remote, e.Pair + ": WRONG-OUTCOME Dropbox");
                if (row.TurnSize != null) {
                    var batch = p.Log.Batch!;
                    HashSet<ExpectedNotice> seen;
                    lock (batch) {
                        Check.Require(!batch.Repaired, $"{row.Id}: unexpected Repair");
                        if (e.Effects.Count != 0) TreeCompare.Multiset(e.Effects.Select(x => (x.Operation.ToString(), x.Target ?? x.Path, x.Side.ToString(), x.Target == null ? "" : x.Path)), batch.Effects, row.Id);
                        seen = [..batch.Notices];
                    }
                    if (row.CheckNotices) {
                        List<ExpectedNotice> notices = [];
                        await foreach (var n in db.Pairs.NoticesAsync(p.Def.Id, ct)) notices.Add(new(n.Path, Enum.Parse<TextKey>(n.Error)));
                        // A later feed observation can clear an informational note; the original write still records it.
                        foreach (var expected in e.Notices) Check.Require(notices.Contains(expected) || seen.Contains(expected), $"{row.Id}: missing {expected}; actual {string.Join(",", notices)}");
                        Check.Require(notices.All(n => e.Notices.Any(ex => ex.Cause == n.Cause)), $"{row.Id}: unexpected notices: {string.Join(",", notices)}");
                    }
                }
                var live = Entries(p);
                var recovered = live.Where(v => v.Bytes != null).Select(v => VersionLedger.Id(v.Bytes!));
                p.Ledger.AssertRecoverable(recovered.Concat(p.Account.History.Select(v =>
                {
                    using var f = p.Account.OpenRevision(v.Rev!);
                    return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
                })).Concat(new RecycleBinReader().RecoveredVersions(pc.Root)));
            }

        }

        void Apply(Pair p, Stimulus x)
        {
            if (x.Side == Side.Local)
                pc.Apply(p.Root, x);
            else
                ChangeRemote(p.Account.User, p.Def.RemoteRoot, x);
        }

        List<TreeEntry> SideEntries(Pair p, Side side) => side == Side.Local ? TreeCompare.Local(p.Def.LocalRoot, inFlight: true).ToList() : TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree;
        List<TreeEntry> Entries(Pair p) => [..TreeCompare.Local(p.Def.LocalRoot, inFlight: true), ..TreeCompare.Remote(p.Account, p.Def.RemoteRoot).Tree];
        async Task Add(PairStart start)
        {
            var root = row.World == WorldKind.Nested && pairs.Count > 0 ? PathNames.Child(parent, "Child") : parent;
            var remote = "/" + PathNames.Name(root);
            Directory.CreateDirectory(pc.At(root));
            var account = new FakeDropbox(clock)
            {
                ChildrenFirstTombstones = row.Id == "P.RenameCloudChildrenFirst",
                ContinuationLatency = row.Id is "P.RenameCloud" or "P.RenameCloudChildrenFirst" ? TimeSpan.FromMilliseconds(1) : TimeSpan.Zero,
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
            var roots = await SyncShark.Host.Host.ReadRootsAsync(new SyncShark.Core.Act.LocalWrites(), pc.At(root), remote, account, ct);
            var def = new PairDef(start.Pair, start.Pair, pc.At(root), remote, account.Provider, start.Pair, (start.Rules ?? new([], [])) is var r && start.FirstSyncDone ? r : r with { FirstSyncs = [new("", start.Policy, OneSidePolicy.RespectDeletes)] }, roots, null);
            await db.Pairs.AddAsync(def, ct);
            if (start.BaseRows is { } rows)
                foreach (var (path, basis) in rows)
                {
                    var local = LocalStat.Read(pc.At(PathNames.Child(root, path)))!;
                    var previousLocal = new LocalFacts(basis.IsFolder, local.FileId, basis.LocalSize ?? 0, basis.LocalMtimeTicks ?? 0);
                    var remoteFacts = basis.RemoteHash == null ? null : (await account.ReadOneAsync(PathNames.RootedDropboxPath(remote, path), ct)).Facts! with
                    {
                        IsFolder = basis.IsFolder, Rev = basis.RemoteRev, Hash = basis.RemoteHash, Size = basis.RemoteSize!.Value, Modified = basis.RemoteModified!.Value
                    };
                    var item = new ItemRow(PathNames.Key(path), path, null, null, null, null, null, 0, null);
                    await db.Base.RecordAsync(def.Id, [new(item, RecordKind.Synced, previousLocal, remoteFacts, null, null, 0)], ct);
                }
            var log = new Log(row.TurnSize == null ? null : row.Expected.SingleOrDefault(e => e.Pair == def.Id), row.Random?.Family == RandomFamily.OnlineOnly);
            var loop = CreateLoop(def, account, log);
            var p = new Pair(def, root, account, loop, log, new());
            pairs.Add(def.Id, p);
            p.Ledger.Observe(Entries(p));
            Start(p);
        }

        async Task Settle()
        {
            static string Signature(TreeEntry e) => e.Path + ":" + e.Access + ":" + (e.Bytes == null ? "/" : VersionLedger.Id(e.Bytes));
            // Use the same real-time quiet interval as the journal catch-up fixture.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var budget = TimeSpan.FromSeconds(EngineSettings.QuietSeconds);
            string? previous = null;
            bool stable = false;
            long samples = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (elapsed.Elapsed >= budget) throw new TimeoutException($"{row.Id}: did not settle within {budget}");
                var head = volume.Head();
                foreach (var task in Tasks.Where(t => t.IsCompleted))
                    await task;
                bool quiet = true;
                bool trace = row.Random?.Family == RandomFamily.OnlineOnly && System.Numerics.BitOperations.IsPow2(++samples);
                var signature = new List<string>();
                foreach (var p in pairs.Values)
                {
                    var status = p.Loop.Status;
                    signature.Add($"{status}:{p.Log.Count}");
                    if (trace) Console.WriteLine($"settle {samples}: {status.Phase}, events={p.Log.Count}");
                    if (status.Phase != PairPhase.Idle) { quiet = false; continue; }
                    var remote = TreeCompare.Remote(p.Account, p.Def.RemoteRoot);
                    var caught = volume.CaughtUp(p.Def.Id, head) && await db.Observed.RemoteCursorAsync(p.Def.Id, ct) == remote.Cursor;
                    if (trace && !caught) Console.WriteLine("settle: awaiting feed cursor");
                    quiet &= caught;
                    if (caught) Heal(p);
                    HashSet<string>? failures = null;
                    if (row.Expected.Any(e => e.Pair == p.Def.Id && e.State == EndState.Failing))
                        await foreach (var notice in db.Pairs.NoticesAsync(p.Def.Id, ct))
                            if (notice.Path != null && notice.Error.StartsWith("Fail", StringComparison.Ordinal)) (failures ??= []).Add(PathNames.Key(notice.Path));
                    await foreach (var dirty in db.Observed.DirtyKeysAsync(p.Def.Id, ct))
                        if (!dirty.Ignored && dirty.NextTryMs != long.MaxValue && failures?.Contains(dirty.Key) != true) {
                            quiet = false;
                            if (trace) Console.WriteLine($"settle: outstanding {dirty.Key}, next={dirty.NextTryMs}");
                        }
                    List<TreeEntry> local;
                    lock (pc) local = TreeCompare.Local(p.Def.LocalRoot, inFlight: true).ToList();
                    signature.AddRange(local.OrderBy(e => e.Path, StringComparer.Ordinal).Select(Signature));
                    signature.Add("Dropbox");
                    signature.AddRange(remote.Tree.OrderBy(e => e.Path, StringComparer.Ordinal).Select(Signature));
                    quiet &= ReferenceEquals(p.Loop.Status, status);
                }

                string current = string.Join("\n", signature);
                if (previous == current)
                {
                    if (quiet && stable)
                        return;
                    clock.AdvanceToNextTimer();
                }

                previous = current;
                stable = quiet;
                await Task.Yield();
            }
        }
    }
}
