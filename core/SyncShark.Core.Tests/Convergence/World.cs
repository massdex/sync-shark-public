using System.Collections.Concurrent;
using SyncShark.Core.Store;
using SyncShark.Core.Loop;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

public enum WorldKind { Single, Nested, IdenticalRoots }
public enum EndState { Converged, Failing, Stopped }
public enum RestartKind { Clean, CrashAfterMember, LoseCursor }
public enum EntryAccess { Normal, Unreadable, ReparseLink, Placeholder }
public enum RandomFamily { Conflicts, FirstSync, Moves, FolderDeletes, Exclusions, FaultsAndRestarts, Churn, OverlappingPairs }
public enum StimulusKind
{
    CreateFile, CreateFolder, Edit, EditKeepingSizeAndTime, Move, RenameCase, Delete,
    ReplaceFileWithFolder, ReplaceFolderWithFile, HardLink, OpenInUse, CloseInUse,
    AddExclusion, RemoveExclusion, SetIgnores, Repair, Retry, ReplaceRoot, RestoreRoot,
    AcceptRootsKeep, AcceptRootsFirstSync, SafeSave, CreateReparseLink, CreatePlaceholder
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
public sealed record InjectFault(string Pair, Fakes.Fault Fault, bool Settle = false, Stimulus? OnFire = null) : CaseStep(Pair, Settle);
public sealed record Restart(string Pair, RestartKind Kind, Fakes.Fault? AtMember = null, bool Settle = false) : CaseStep(Pair, Settle);

public sealed record ExpectedEffect(Side Side, Op Operation, string Path, string? Target = null);
public sealed record ExpectedNotice(string? Path, TextKey Cause);
/// <summary>Effects is an exact multiset: each listed effect occurs exactly its listed multiplicity, no other effect occurs, and order is not asserted.</summary>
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
/// <summary>Assert the held item's notice and no additional attempt since the hold checkpoint.</summary>
public sealed record ExpectHeld(string Pair, string Path, Op Attempt, TextKey Notice, bool Settle = false) : CaseStep(Pair, Settle);
public sealed record FamilyRun(RandomFamily Family, IReadOnlyList<int> Seeds);
public sealed record CaseRow(string Id, WorldKind World, StartState Setup, IReadOnlyList<CaseStep> Steps,
    IReadOnlyList<ExpectedPair> Expected, string? DroppedReason = null, bool RemovableVolumeOnly = false, FamilyRun? Random = null);

public sealed class World(WorldKind kind, int seed)
{
    private sealed class Log : ILog {
        internal readonly ConcurrentQueue<string> Lines = new();
        public void Line(string text) => Lines.Enqueue(text);
        internal IEnumerable<ExpectedEffect> Effects() {
            foreach (var line in Lines) {
                var fields=line.Split(LogLine.FieldSeparator);
                if(fields[0]!="Effect") continue;
                Check.Require(fields.Length==LogLine.RecordFieldCount-1 && LogLine.TryUnescape(fields[2],out _),line);
                LogLine.TryUnescape(fields[2],out var path);
                Check.Require(LogLine.TryUnescape(fields[3],out var target),line);
                yield return new(Enum.Parse<Side>(fields[4]),Enum.Parse<Op>(fields[1]),path,target.Length==0 ? null : target);
            }
        }
    }
    private sealed record Pair(PairDef Def,string Root,FakeDropbox Account,PairLoop Loop,Log Log,VersionLedger Ledger);
    internal static void ChangeRemote(FakeDropboxUser user,string root,Stimulus s) {
        var p=PathNames.RootedDropboxPath(root,PathNames.NormalizeRelative(s.Path));
        switch(s.Operation) {
            case StimulusKind.ReplaceFileWithFolder: user.Delete(p); goto case StimulusKind.CreateFolder;
            case StimulusKind.CreateFolder: user.CreateFolder(p); break;
            case StimulusKind.ReplaceFolderWithFile: user.Delete(p); goto case StimulusKind.CreateFile;
            case StimulusKind.CreateFile: user.Create(p,s.Bytes!,s.Modified?.ToUnixTimeSeconds()); break;
            case StimulusKind.Edit: user.Edit(p,s.Bytes!,s.Modified?.ToUnixTimeSeconds()); break;
            case StimulusKind.Move: case StimulusKind.RenameCase: user.Move(p,PathNames.RootedDropboxPath(root,PathNames.NormalizeRelative(s.Target!))); break;
            case StimulusKind.Delete: user.Delete(p); break;
            default: throw new InvalidDataException($"Not a remote operation: {s.Operation}");
        }
    }
    public async Task RunAsync(CaseRow row,CancellationToken ct) {
        Console.WriteLine($"case {row.Id}, seed {seed}");
        if(row.DroppedReason!=null) { Console.WriteLine(row.DroppedReason); return; }
        Check.Require(row.World==kind,row.Id);
        using var pc=new PcUser(); var clock=new FakeTimeProvider();
        var parent="Parent"; Directory.CreateDirectory(pc.At(parent));
        foreach(var e in row.Setup.PcTree) pc.Seed(parent,e);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using var db=await Db.OpenAsync(pc.At("fixture.sqlite"),ct);
        await using var volume=new VolumeFeed(Path.GetPathRoot(pc.Root)!,db.Observed,new Log());
        Dictionary<string,Pair> pairs=[]; List<Task> tasks=[];
        try {
            foreach(var config in row.Setup.Pairs) await Add(config);
            tasks.Add(volume.RunAsync(stop.Token));
            if(row.Setup.Pairs.Any(s=>s.BaseRows is null)) await Settle(true);
            foreach(var p in pairs.Values) p.Log.Lines.Clear();
            foreach(var s in row.Steps) {
                ct.ThrowIfCancellationRequested();
                if(s is AddPair a) await Add(a.Configuration);
                else {
                    var p=pairs[s.Pair];
                    switch(s) {
                        case InjectFault f: p.Account.Faults.Add(f.Fault); if(f.OnFire is {} edit) p.Account.RacingEdit=_=>Apply(p,edit); break;
                        case Stimulus {Operation:StimulusKind.Repair} x: p.Loop.RequestRepair(string.IsNullOrEmpty(x.Path)?null:x.Path); break;
                        case Stimulus {Operation:StimulusKind.Retry} x: await db.Pairs.RetryAsync(s.Pair,x.Path,ct); break;
                        case Stimulus x when x.Operation is StimulusKind.AddExclusion or StimulusKind.RemoveExclusion or StimulusKind.SetIgnores:
                            var rules=(await db.Pairs.ListAsync(ct)).Single(d=>d.Id==s.Pair).Rules;
                            var exclusion=new Exclusion(x.Side,x.Path);
                            rules=x.Operation switch { StimulusKind.AddExclusion=> rules with {Exclusions=[..rules.Exclusions,exclusion]}, StimulusKind.RemoveExclusion=>rules with {Exclusions=rules.Exclusions.Where(e=>e!=exclusion).ToArray()}, _=>rules with {Ignores=IgnoreRule.Parse(x.Target??x.Path)} };
                            await p.Loop.UpdateRulesAsync(rules,x.Path,ct); break;
                        case Stimulus x:
                            var removes=x.Operation is StimulusKind.Delete or StimulusKind.Edit or StimulusKind.EditKeepingSizeAndTime or StimulusKind.SafeSave or StimulusKind.ReplaceFileWithFolder or StimulusKind.ReplaceFolderWithFile;
                            var before=removes ? (await SideEntries(p,x.Side)).Where(e=>PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path),PathNames.Key(x.Path))).ToArray() : [];
                            Apply(p,x);
                            if(removes) p.Ledger.UserRemoved(before,await Entries(p));
                            else if(x.Bytes!=null) p.Ledger.Observe([new(x.Path,x.Bytes)]);
                            break;
                        default: throw new NotSupportedException(s.GetType().Name);
                    }
                }
                if(s.Settle) await Settle(false);
            }
            await Settle(false);
            foreach(var e in row.Expected) {
                var p=pairs[e.Pair];
                TreeCompare.Equal(e.PcTree,TreeCompare.Local(p.Def.LocalRoot),e.Pair+" PC");
                TreeCompare.Equal(e.RemoteTree,(await TreeCompare.Remote(p.Account,p.Def.RemoteRoot,ct)).Tree,e.Pair+" Dropbox");
                TreeCompare.Multiset(e.Effects,p.Log.Effects(),e.Pair+" effects");
                List<ExpectedNotice> notices=[];
                await foreach(var n in db.Pairs.NoticesAsync(e.Pair,ct)) notices.Add(new(n.Path,Enum.Parse<TextKey>(n.Error.Split('\t')[0])));
                TreeCompare.Multiset(e.Notices,notices,e.Pair+" notices");
                var def=(await db.Pairs.ListAsync(ct)).Single(d=>d.Id==e.Pair);
                Check.Require((p.Loop.Status.Phase==PairPhase.Stopped)==(e.State==EndState.Stopped) && def.LastError==e.PairError?.ToString(),e.Pair+" terminal state");
                if(e.State!=EndState.Stopped) await CompareSides(p,def,e,true);
                var live=await Entries(p); var recovered=live.Where(v=>v.Bytes!=null).Select(v=>VersionLedger.Id(v.Bytes!));
                p.Ledger.AssertRecoverable(recovered.Concat(p.Account.History.Select(v=>{using var f=p.Account.OpenRevision(v.Rev!); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));})).Concat(new RecycleBinReader().RecoveredVersions(pc.Root)));
            }
            foreach(var e in row.Expected.Where(e=>e.State!=EndState.Stopped)) {
                var p=pairs[e.Pair]; var start=p.Log.Lines.Count; p.Loop.RequestRepair();
                do { await Settle(false); } while (!p.Log.Lines.Skip(start).Any(IsRepairEnd));
                var end=p.Log.Lines.Skip(start).Last(IsRepairEnd).Split(LogLine.FieldSeparator);
                var marked=int.Parse(end[3].Split(';').Single(part=>part.StartsWith("marked=",StringComparison.Ordinal))["marked=".Length..],System.Globalization.CultureInfo.InvariantCulture);
                Check.Require(marked<=e.RepairOnly.Count+e.Notices.Count(n=>n.Cause.ToString().StartsWith("Fail",StringComparison.Ordinal)),e.Pair+": Repair marked unexpected rows");
                var def=(await db.Pairs.ListAsync(ct)).Single(d=>d.Id==e.Pair);
                await CompareSides(p,def,e,false);
            }
        } finally { stop.Cancel(); try { await Task.WhenAll(tasks); } catch(OperationCanceledException) when(stop.IsCancellationRequested) {} }
        static bool IsRepairEnd(string line) {
            var f=line.Split(LogLine.FieldSeparator); return f.Length==LogLine.RecordFieldCount-1 && f[0]=="Stage" && f[1]==nameof(TextKey.StageRepair) && f[^1]==LogLine.EndedOutcome;
        }
        async Task CompareSides(Pair p,PairDef def,ExpectedPair e,bool beforeRepair) {
            var scope=new PathScope(def,new DriveInfo(Path.GetPathRoot(pc.Root)!).DriveType);
            var exceptions=e.Notices.Where(n=>n.Cause.ToString().StartsWith("Fail",StringComparison.Ordinal) || n.Cause==TextKey.InfoCapitalsDiffer).Where(n=>n.Path!=null).Select(n=>n.Path!).Concat(e.SameStamp??[]).Concat(beforeRepair ? e.RepairOnly : []).Select(PathNames.Key).ToArray();
            bool Included(TreeEntry entry) => !scope.Excludes(entry.Path,entry.Path,entry.Bytes==null) && !exceptions.Any(k=>PathNames.IsSelfOrUnderKey(PathNames.Key(entry.Path),k));
            TreeCompare.Equal(TreeCompare.Local(def.LocalRoot).Where(Included),(await TreeCompare.Remote(p.Account,def.RemoteRoot,ct)).Tree.Where(Included),def.Id+": convergence");
        }
        void Apply(Pair p,Stimulus x) { if(x.Side==Side.Local) pc.Apply(p.Root,x); else ChangeRemote(p.Account.User,p.Def.RemoteRoot,x); }
        async Task<List<TreeEntry>> SideEntries(Pair p,Side side) => side==Side.Local ? TreeCompare.Local(p.Def.LocalRoot).ToList() : (await TreeCompare.Remote(p.Account,p.Def.RemoteRoot,ct)).Tree;
        async Task<List<TreeEntry>> Entries(Pair p) => [..TreeCompare.Local(p.Def.LocalRoot),..(await TreeCompare.Remote(p.Account,p.Def.RemoteRoot,ct)).Tree];
        async Task Add(PairStart start) {
            var root=kind==WorldKind.Nested && pairs.Count>0 ? PathNames.Child(parent,"Child") : parent;
            var remote="/"+PathNames.Name(root);
            Directory.CreateDirectory(pc.At(root));
            var account=new FakeDropbox(clock){ServerOffset=start.Clock?.Offset??TimeSpan.Zero};
            account.User.CreateFolder(remote);
            foreach(var e in start.RemoteTree) ChangeRemote(account.User,remote,new(start.Pair,Side.Remote,e.Bytes is null ? StimulusKind.CreateFolder : StimulusKind.CreateFile,e.Path,Bytes:e.Bytes,Modified:e.Modified));
            if(start.Deletions.Count!=0) throw new InvalidDataException("Fake account has no deletion-record seeding interface");
            var roots=await Roots.ReadAsync(pc.At(root),remote,account,ct);
            var def=new PairDef(start.Pair,start.Pair,true,pc.At(root),remote,account.Provider,start.Pair,start.Rules??new([],[]),start.Policy,start.FirstSyncDone,roots,null);
            if(start.BaseRows is {} rows) await db.Base.ImportAsync(def,SeedRows(rows),ct); else await db.Pairs.AddAsync(def,ct);
            var log=new Log(); var loop=new PairLoop(def,db,volume,account,account,SettingsParser.Load(),log,clock);
            var p=new Pair(def,root,account,loop,log,new()); pairs.Add(def.Id,p);
            p.Ledger.Observe(await Entries(p)); tasks.Add(loop.RunAsync(stop.Token));
            async IAsyncEnumerable<ItemRow> SeedRows(IReadOnlyDictionary<string,BaseFacts> bases) {
                foreach(var (path,b) in bases) {
                    var local=LocalStat.Read(pc.At(PathNames.Child(root,path))); var r=(await account.ReadOneAsync(PathNames.RootedDropboxPath(remote,path),ct)).Facts;
                    yield return new(PathNames.Key(path),path,local==null?null:PathNames.Name(path),r==null?null:PathNames.Name(path),local,r,b with {LocalFileId=local?.FileId},0,null);
                }
            }
        }
        async Task Settle(bool setup) {
            var head=volume.Head();
            var drains=pairs.Values.Where(p=>p.Loop.Status.Phase is not (PairPhase.Stopped or PairPhase.Repairing)).Select(p=>volume.DrainAsync(p.Def.Id,ct)).ToArray();
            string? previous=null; bool stable=false;
            while(true) {
                ct.ThrowIfCancellationRequested(); foreach(var task in tasks.Where(t=>t.IsCompleted)) await task;
                bool quiet=drains.All(d=>d.IsCompleted) && pairs.Values.All(p=>p.Loop.Status.Phase is PairPhase.Idle or PairPhase.Stopped);
                var signature=new List<string>();
                if(quiet) await Task.WhenAll(drains);
                foreach(var p in pairs.Values) {
                    var status=p.Loop.Status; signature.Add($"{status}:{p.Log.Lines.Count}");
                    if(!quiet || status.Phase==PairPhase.Stopped) continue;
                    var remote=await TreeCompare.Remote(p.Account,p.Def.RemoteRoot,ct);
                    var cursor=await db.Observed.LocalCursorAsync(p.Def.Id,ct);
                    quiet &= cursor?.JournalId==head.JournalId && cursor.NextUsn>=head.NextUsn && await db.Observed.RemoteCursorAsync(p.Def.Id,ct)==remote.Cursor;
                    var expected=setup ? null : row.Expected.FirstOrDefault(e=>e.Pair==p.Def.Id);
                    await foreach(var dirty in db.Observed.DirtyKeysAsync(p.Def.Id,ct)) quiet &= expected?.Notices.Any(n=>n.Path!=null && PathNames.IsSelfOrUnderKey(dirty.Key,PathNames.Key(n.Path)))==true;
                    foreach(var e in TreeCompare.Local(p.Def.LocalRoot).Concat(remote.Tree).OrderBy(e=>e.Path,StringComparer.Ordinal)) signature.Add(e.Path+":"+(e.Bytes==null?"/":VersionLedger.Id(e.Bytes)));
                }
                string current=string.Join("\n",signature);
                if(previous==current) { if(quiet && stable) return; clock.AdvanceToNextTimer(); }
                previous=current; stable=quiet; await Task.Yield();
            }
        }
    }
}
