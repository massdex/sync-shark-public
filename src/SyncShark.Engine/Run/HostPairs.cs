using System.Runtime.ExceptionServices;
using System.Text.Json;
using Massdex.SyncShark.Engine.Executor;

namespace Massdex.SyncShark.Engine.Run;

/// <summary>Adds, removes and reconfigures pairs under the host's commands gate, publishing each change to overlapping pairs first.</summary>
internal sealed class HostPairs(Host host)
{
    internal async Task AddPairAsync(PairConfig pair,CancellationToken ct)
    {
        if (!PathNames.IsDropboxRoot(pair.DropboxRoot)) throw new EngineRequestException(TextKey.DropboxPathInvalid,(TextArg.Path,pair.DropboxRoot));
        var (m,db,token,provisional)=await RegisterPairAsync(pair,ct); bool stands=false; ExceptionDispatchInfo? failed=null;
        try
        {
            await m.Setup; await host.Commands.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested(); var all=await host.Configurations(token); all.Add(m.Pair);
                m.Paths=new(m.Pair,all,m.Type,host.Settings.DefaultIgnoreRules);
                await PublishParents(pair,all,async ()=>
                {
                    await db.SavePairAsync(m.Pair,token); stands=true;
                    // Adapters need the stored row. A failure undoes it here; a row that still stands (undo refused or faulted) is published to its parents like any stored pair and never started here; committed, the host owns the lifetime and Start runs in this hold.
                    try { m.Admitted=true; m.Local=null!; m.Dropbox=null!; await host.Life.Adapters(m,token); await host.Life.Membership(m,false,token); }
                    catch(Exception e)
                    {
                        failed=ExceptionDispatchInfo.Capture(e);
                        try { stands=await db.RemovePairAsync(pair.PairId,CancellationToken.None) is {} refused && refused!=TextKey.PairUnknown; } catch(Exception undo) { failed=ExceptionDispatchInfo.Capture(undo); }
                        if(!stands) { m.Admitted=false; throw; } return true;
                    }
                    lock(m) m.Opening=CancellationTokenSource.CreateLinkedTokenSource(host.Shutdown.Token); host.Life.Start(m); return true;
                },token); failed?.Throw();
            }
            finally {host.Commands.Release();}
        }
        catch
        {
            await host.Commands.WaitAsync(CancellationToken.None);
            try
            {
                if(host.Members.TryGetValue(pair.PairId,out var current) && ReferenceEquals(m,current) && !stands)
                { host.Members.TryRemove(pair.PairId,out _); await host.Life.Membership(m,true,CancellationToken.None); }
            }
            finally {host.Commands.Release();}
            throw;
        }
        finally { if(!stands || failed==null) provisional.Dispose(); } // decided in the commit hold: a failed add's standing row keeps its member and source for Launch or Drain
    }
    // Under the gate: open or create storage, refuse a known pair id, attach the member and start reading its actual roots.
    private async Task<(HostMember Member,IStore Store,CancellationToken Token,CancellationTokenSource Provisional)> RegisterPairAsync(PairConfig pair,CancellationToken ct)
    {
        await host.Commands.WaitAsync(ct);
        try
        {
            var db=await host.Open(false,ct) ?? await host.Open(true,ct) ?? throw new EngineRequestException(TextKey.StatusUnavailable);
            if(host.Members.ContainsKey(pair.PairId) || await db.PairAsync(pair.PairId,ct)!=null) throw new EngineRequestException(TextKey.PairChangedDuringRequest);
            var m=host.Life.Attach(pair); var provisional=m.Opening=CancellationTokenSource.CreateLinkedTokenSource(ct); var token=provisional.Token;
            m.Setup=Task.Run(async ()=>
            {
                var (roots,drive,type)=await host.Life.ReadRoots(m,token);
                if(roots?.IsValid()!=true || type==DriveType.Unknown) throw new EngineRequestException(TextKey.RootUnavailable);
                m.Pair=pair with {Roots=roots,Drive=drive}; m.Type=type;
            });
            return (m,db,token,provisional);
        }
        finally {host.Commands.Release();}
    }
    private Task PublishParents(PairConfig child,IReadOnlyList<PairConfig> pairs,Func<Task<bool>> commit,CancellationToken ct)
    {
        var parents=host.Members.Values.Where(x=>x.Pair.PairId!=child.PairId && (Under(x.Pair,child,Side.Local)!=null || Under(x.Pair,child,Side.Dropbox)!=null))
            .OrderBy(x=>x.Pair.PairId,StringComparer.Ordinal).ToArray();
        var before=host.PublishedPairs;
        return host.OutsideCommands(()=>Publish(0));
        async Task Publish(int index)
        {
            if(index<parents.Length)
            {
                var outer=parents[index];var paths=new List<string>();
                foreach(var side in new[]{Side.Local,Side.Dropbox}) if(Under(outer.Pair,child,side) is {} rel)
                {var mapped=await Mapped(outer.Pair,side,rel,ct);paths.Add(mapped.LocalPath);paths.Add(mapped.DropboxPath);}
                await outer.Queue.PublishAsync(paths,()=>Publish(index+1),ct); return;
            }
            await host.Command(async ()=>
            {
                if(host.Stopped.IsCancellationRequested || !ReferenceEquals(before,host.PublishedPairs)) throw new EngineRequestException(TextKey.PairChangedDuringRequest);
                if(!await commit()) return;
                lock(host.Members) {host.PublishedPairs=pairs; foreach(var outer in parents) outer.Paths=new(outer.Pair,pairs,outer.Type,host.Settings.DefaultIgnoreRules);}
            },ct,preempt:true);
        }
    }
    private static string? Under(PairConfig parent,PairConfig child,Side side) => side == Side.Local ? PathNames.RelativeUnderLocalRoot(parent.LocalRoot,child.LocalRoot) :
        parent.ConnectionId==child.ConnectionId ? PathNames.RelativeUnderDropboxRoot(PathNames.TrimDropboxRoot(parent.DropboxRoot),PathNames.TrimDropboxRoot(child.DropboxRoot)) : null;
    internal async Task<TextKey?> RemovePairAsync(string pairId,CancellationToken ct)
    {
        TextKey? cause=null;
        await host.Command(async () =>
        {
            PairConfig p;
            try { p=await host.Required(pairId,ct); }
            // An undecodable definition never launched: no member, reservation or owner scope exists, so remove the row only.
            catch(Exception e) when(e is InvalidDataException or JsonException && host.Store!=null && !host.Members.ContainsKey(pairId))
            { cause=await host.Store!.RemovePairAsync(pairId,ct); return; }
            var all=await host.Configurations(ct); var owed=new HashSet<(string,Scope)>();
            foreach (var side in new[]{Side.Local,Side.Dropbox})
            {
                var owner=all.Where(q => q.Enabled && q.PairId!=pairId).Select(q => (q,rel:Under(q,p,side))).Where(x => !string.IsNullOrEmpty(x.rel)).OrderBy(x => PathNames.Depth(x.rel!)).FirstOrDefault();
                if (owner.q==null || !p.Enabled) continue;
                owed.Add((owner.q.PairId,await Mapped(owner.q,side,owner.rel!,ct)));
            }
            var m=host.Members.TryGetValue(pairId,out var member)?member:host.Life.Attach(p);
            if(Interlocked.Increment(ref m.Closing)!=1) {Interlocked.Decrement(ref m.Closing);throw new EngineRequestException(TextKey.PairChangedDuringRequest);}
            bool committed=false;
            try {
                await HostLifecycle.Drain(m);
                await PublishParents(p,all.Where(x=>x.PairId!=pairId).ToArray(),async ()=>
                {cause=await host.Store!.RemovePairAsync(pairId,ct,owed.ToArray());return committed=cause==null;},ct);
            } finally {
                if(committed) {
                    try {
                        if((m.Local==null || p.Roots==null) && host.ReleaseReservation!=null) await host.ReleaseReservation(p,CancellationToken.None);
                        else await host.Life.Membership(m,true,CancellationToken.None);
                    } finally {
                        host.Members.TryRemove(pairId,out _);host.Paused.TryRemove(pairId,out _);host.Life.ReleaseTrim(m,true);
                        foreach(var id in owed.Select(x=>x.Item1).Distinct()) if(host.Members.TryGetValue(id,out var owner)) host.Life.WakeRepair(owner);
                    }
                } else {Interlocked.Decrement(ref m.Closing);if(!host.Stopped.IsCancellationRequested && !host.IsPaused(pairId)) host.Life.Launch(m,all);}
            }
        },ct,preempt:true); return cause;
    }
    internal async Task<Scope> Mapped(PairConfig pair,Side side,string path,CancellationToken ct)
    {
        var binding=await host.Store!.FindAsync(pair.PairId,side,PathNames.KeyFor(side,path),ct);
        if(binding!=null) return new(binding.LocalPath,binding.DropboxPath);
        var destination=await ItemSync.CounterpartAsync(pair,side,path,host.Store,ct);
        return side==Side.Local ? new(path,destination) : new(destination,path);
    }
    internal async Task<(ExclusionOutcome? Outcome,long CopyFiles,long CopyBytes,long RemoveFiles,long RemoveBytes,string? RecoveryPlace,TextKey? Cause)> SetExclusionAsync(string pairId,Exclusion exclusion,bool include,bool confirmed,CancellationToken ct)
    {
        try { if (Path.IsPathRooted(exclusion.Path)) throw new ArgumentException(); exclusion=exclusion with {Path=PathNames.NormalizeRelative(exclusion.Path)}; }
        catch (ArgumentException e) { throw new EngineRequestException(TextKey.ExclusionPathInvalid,(TextArg.Path,exclusion.Path),(TextArg.Message,e.Message)); }
        await host.Commands.WaitAsync(ct);
        try
        {
            var p=await host.Required(pairId,ct);
            // A preview is a query: it reads without admission and prepares a cold member's scope inside its own gated read (Exclude).
            var m=include || exclusion.Keep || confirmed ? await host.Life.Ready(p,ct) : host.Members.TryGetValue(pairId,out var existing) ? existing : host.Life.Attach(p);
            var matches=p.Exclusions.Where(e=>e.Side==exclusion.Side && PathNames.Same(e.Path,exclusion.Path));
            var selected=matches.FirstOrDefault(e=>e.ConfiguredSide==exclusion.Side)
                ?? (include?matches.FirstOrDefault():null);
            var list=p.Exclusions.Where(e=>selected==null || (selected.Token is {} id ? e.Token!=id : e!=selected)).ToList();
            if(!include) list.Add(exclusion);
            var next=p with {Exclusions=list};
            if (!include && !exclusion.Keep) return await Exclude(m,next,exclusion,confirmed,ct,selected);
            var mapped=await Mapped(p,exclusion.Side,exclusion.Path,ct);
            Func<CancellationToken,Task<SyncedEntry?>>? retire=null;
            // A no-keep exclusion's removed side was the app's removal: forget leftover bindings so the kept copy comes back.
            if (include && selected is {Keep:false} removed && !new PathScope(next,[],m.Type).Excludes(mapped.LocalPath,mapped.DropboxPath,true))
            {
                var side=removed.Side==Side.Local?m.Local:m.Dropbox; var root=PathNames.KeyFor(removed.Side,removed.Path);
                var store=host.Store!;
                // Runs as gated work in the publication's hold: Pause or Stop ends the walk between durable retirements, the exclusion still stands and a reissued Include walks what remains.
                // The proved-absent top binding maps both spellings of the owed scope, so it is returned for the rule's own transaction instead of retired here.
                retire=async work=>
                {
                    await foreach(var child in store.DescendantsAsync(p.PairId,removed.Side,root,work))
                        if(await side.ReadOneAsync(child.PathOn(removed.Side),work)==null) { work.ThrowIfCancellationRequested(); await store.CommitAsync(p.PairId,child,null,null,null,work); }
                    return await store.FindAsync(p.PairId,removed.Side,root,work) is {} top && await side.ReadOneAsync(top.PathOn(removed.Side),work)==null ? top : null;
                };
            }
            await Change(m,next,include ? [mapped] : [],ct,mapped,selected:selected,retire:retire); return (ExclusionOutcome.Applied,0,0,0,0,null,null);
        }
        finally { host.Commands.Release(); }
    }
    private async Task Change(HostMember m,PairConfig next,IReadOnlyList<Scope> returned,CancellationToken ct,Scope? footprint=null,bool excluding=false,Exclusion? selected=null,Func<CancellationToken,Task<SyncedEntry?>>? retire=null)
    {
        var scope=new PathScope(next,await host.Configurations(ct),m.Type,host.Settings.DefaultIgnoreRules);
        var owed=returned.Where(s => excluding || !scope.Excludes(s.LocalPath,s.DropboxPath,true)).Select(s => (next.PairId,s)).Distinct().ToArray();
        var expected=m.Pair; var before=host.PublishedPairs;
        await host.OutsideCommands(()=>m.Queue.PublishAsync(footprint==null ? [string.Empty] : [footprint.LocalPath,footprint.DropboxPath],()=>host.Command(async ()=>
        {
            if(!host.Members.TryGetValue(next.PairId,out var current) || current!=m || !ReferenceEquals(m.Pair,expected) || !ReferenceEquals(before,host.PublishedPairs))
                throw new EngineRequestException(TextKey.PairChangedDuringRequest);
            // The store publishes the committed reset view through PairChanged; never overwrite it with this pre-commit snapshot (K04).
            if(retire==null) { await host.Store!.SavePairAsync(next,ct,owed,selected); return; }
            // One preemptible unit: the walk, then the top retirement, rule and owed scope in one transaction, all or none.
            await host.GatedWork(m,ct,async work=>{ var top=await retire(work); work.ThrowIfCancellationRequested(); await host.Store!.SavePairAsync(next,work,owed,selected,top); return true; });
        },ct),ct));
        if(owed.Length!=0 && !excluding) host.Life.WakeRepair(m); // A confirmed exclusion runs its own owed scope.
    }
    internal Task SetIgnoresAsync(string pairId,IReadOnlyList<string> rules,CancellationToken ct) => host.Command(async () =>
    {
        var p=await host.Required(pairId,ct); var m=await host.Life.Ready(p,ct);
        var edited=IgnoreRule.Normalize(rules.SelectMany(IgnoreRule.ParseForEdit).ToArray()).Select(IgnoreRule.Format).ToArray();
        bool broadened=IgnoreRule.Normalize(p.IgnoreRules.SelectMany(IgnoreRule.Parse).ToArray()).Select(IgnoreRule.Format).Except(edited).Any();
        await Change(m,p with {IgnoreRules=edited},broadened ? [new("","")] : [],ct);
    },ct);
    private async Task<(ExclusionOutcome?,long,long,long,long,string?,TextKey?)> Exclude(HostMember m,PairConfig next,Exclusion exclusion,bool confirmed,CancellationToken ct,Exclusion? selected)
    {
        var executor=new Exclusions(); var v=await host.GatedWork(m,ct,async work=>
        {
            if (m.Paths==null)
            {
                await host.Life.Adapters(m,work);
                m.Type=(await m.Local.RootAsync(work)).LocalDriveType ?? DriveType.Unknown;
                m.Paths=new(m.Pair,await host.Configurations(work,false),m.Type,host.Settings.DefaultIgnoreRules);
            }
            return await executor.PreviewAsync(m.Pair,exclusion,m.Local,m.Dropbox,host.Store!,m.Paths,work);
        });
        var place=v.RemoveFiles==0 ? null : exclusion.Side==Side.Local && m.Type==DriveType.Removable ? Path.Combine(Path.GetPathRoot(m.Pair.LocalRoot)!,ResourceNames.RootBinFolder) : Text.Get(v.RecoveryPlace);
        ExclusionOutcome? outcome=null;TextKey? cause=v.BlockedByProtected ? TextKey.FailExcludeHoldsProtected : null;
        if (confirmed)
        {
            var mapped=await Mapped(m.Pair,exclusion.Side,exclusion.Path,ct);
            await Change(m,next,[mapped],ct,mapped,true,selected);
            // The owed scope's single owner runs it; Commands is released so an Include or publication can still proceed.
            (ExclusionOutcome Outcome, TextKey? Cause) applied=(ExclusionOutcome.Pending,null); bool ran=false;
            var run=host.Life.ClaimRepair(m,ct,async token=>{ran=true;applied=await host.Life.FinishExclusion(m,mapped,exclusion,token);},false);
            if(run!=null) await host.OutsideCommands(()=>run);
            // A Repair already running keeps the slot; the woken owed run applies this scope after it.
            if(!ran) host.Life.WakeRepair(m);
            (outcome,cause)=applied;
        }
        return (outcome,v.CopyFiles,v.CopyBytes,v.RemoveFiles,v.RemoveBytes,place,cause);
    }
}
