namespace Massdex.SyncShark.Engine.Executor;

/// <summary>Merge direct children on the written side, then remove only the selected source.</summary>
public sealed class FolderMerge
{
    /// <summary>Move eligible branches whole; recurse only on folder collisions or a definite move-size refusal.</summary>
    public Task<RemovalResult> ApplyAsync(PairConfig pair, EngineSettings settings, Action<RunEvent> events, PathScope paths, Entry moved, Entry destination, Side written, ISide local, ISide dropbox, IStore store, Func<Scope,IEnumerable<Change>> heldInput, Func<Scope,Side,Recovery.Folder,CancellationToken,Task> populate, Func<SyncedEntry?,Scope,Scope?,CancellationToken,Task> compareOldBinding, CancellationToken ct,Func<Entry,Entry,Entry?,SyncedEntry?,CancellationToken,Task<EffectOutcome>>? collide=null,Func<(JournalPosition? Local,string? Dropbox),bool>? coversThrough=null,Func<CancellationToken,Task>? merged=null) =>
        new MergeWalk(pair,settings,events,paths,written,local,dropbox,store,heldInput,populate,compareOldBinding,ct,collide,coversThrough).Merge(moved,destination,merged);

    /// <summary>A folder holding KEEP content on the written side is moved child by child; a Dropbox mount, or a folder holding one, is never split and holds with a notice.</summary>
    internal static async Task<bool> SplitsForKeepAsync(PathScope paths,ISide writer,Entry folder,CancellationToken ct)
    {
        var kept=false;
        foreach(var e in paths.Exclusions)
            if(!kept && e.Keep && PathNames.IsSelfOrUnder(e.Path,folder.Path) && !PathNames.Same(e.Path,folder.Path) && paths.KeepCovers(writer.Side,PathNames.KeyFor(writer.Side,e.Path)))
                kept=await writer.ReadOneAsync(e.Path,ct)!=null;
        if(kept && !await SplittableAsync(writer,folder,ct)) throw new ItemFailedException(folder.Path,TextKey.FailMoveSharedFolder,null);
        return kept;
    }

    private static async Task<bool> SplittableAsync(ISide writer,Entry folder,CancellationToken ct)
    {
        if(writer.Side==Side.Local) return true;
        if(folder.SharedRoot) return false;
        await foreach(var listed in writer.ReadAllAsync(folder.Path,new(false,true),ct)) if(listed.Entry?.SharedRoot==true) return false;
        return true;
    }

    private sealed class MergeWalk(PairConfig pair, EngineSettings settings, Action<RunEvent> events, PathScope paths, Side written, ISide local, ISide dropbox, IStore store, Func<Scope,IEnumerable<Change>> heldInput, Func<Scope,Side,Recovery.Folder,CancellationToken,Task> populate, Func<SyncedEntry?,Scope,Scope?,CancellationToken,Task> compareOldBinding, CancellationToken ct,Func<Entry,Entry,Entry?,SyncedEntry?,CancellationToken,Task<EffectOutcome>>? collide,Func<(JournalPosition? Local,string? Dropbox),bool>? coversThrough)
    {
        private ISide Writer => written==Side.Local?local:dropbox;
        private ISide Peer => written==Side.Local?dropbox:local;
        private Side Other => PathNames.Other(written);

        internal async Task<RemovalResult> Merge(Entry moved,Entry destination,Func<CancellationToken,Task>? merged=null,string? peerDestination=null)
        {
            if(!moved.IsFolder || !destination.IsFolder || PathNames.IsSelfOrUnder(destination.Path,moved.Path) || PathNames.IsSelfOrUnder(moved.Path,destination.Path)) throw new ChangedUnderneathException(moved.Path);
            if(await Writer.ReadOneAsync(moved.Path,ct)!=moved || await Writer.ReadOneAsync(destination.Path,ct)!=destination) throw new ChangedUnderneathException(moved.Path);
            var sourceParent=await FolderDelete.MapAsync(pair,store,written,moved.Path,ct);
            var destParent=peerDestination ?? await FolderDelete.MapAsync(pair,store,written,destination.Path,ct);
            bool retained=false,keptOnly=true; RemovalResult? unfinished=null;ItemFailedException? deferred=null;
            await foreach(var listed in Writer.ReadAllAsync(moved.Path,new(false,true),ct))
            {
                if(listed.Entry is not {} child || child.Skip is nameof(TextKey.SkipUnreadable) or nameof(TextKey.SkipLink) or nameof(TextKey.SkipOnlineOnly)) {retained=true;keptOnly=false;continue;}
                try
                {
                    var result=await MergeChildAsync(child,destination.Path,sourceParent,destParent);
                    if(result.Outcome==RemovalOutcome.Retained) {retained=true;keptOnly&=result.Cause==TextKey.FailExcludeHoldsProtected;}
                    else if(result.Outcome is not (RemovalOutcome.Removed or RemovalOutcome.Published)) unfinished??=result;
                }
                catch(ItemFailedException wait) when(wait.Disposition==FailureDisposition.TemporaryNoEffect) {deferred=ItemFailedException.Later(deferred,wait,settings.Clock);}
            }
            if(deferred!=null) throw deferred;
            if(unfinished!=null) return unfinished;
            var saved=await store.FindAsync(pair.PairId,written,PathNames.KeyFor(written,moved.Path),ct);
            if(retained) return keptOnly ? await SettleKeptAsync(moved,destination,saved,destParent) : new(RemovalOutcome.Retained,moved,null);
            if(saved!=null && saved.IdOn(written)!=moved.Id) return new(RemovalOutcome.Retained,moved,TextKey.FailChanged);
            if(merged!=null) await merged(ct);
            var removal=await new FolderDelete().ApplyAsync(pair,settings,events,paths,moved,saved,written,written==Side.Local?ActionKind.MoveLocal:ActionKind.MoveDropbox,local,dropbox,store,heldInput,populate,compareOldBinding,ct,coversThrough:coversThrough);
            // An emptied shell that only a configured rule still protects settles like a kept one, never as a repeated failure.
            return removal is {Outcome:RemovalOutcome.Retained,Cause:TextKey.FailExcludeHoldsProtected} ? await SettleKeptAsync(moved,destination,saved,destParent) : removal;
        }

        private async Task<RemovalResult> MergeChildAsync(Entry child,string destination,string sourceParent,string destParent)
        {
            var reading=written;
            try
            {
                var to=PathNames.Child(destination,PathNames.Name(child.Path));
                var binding=await store.FindAsync(pair.PairId,written,PathNames.KeyFor(written,child.Path),ct);
                var leaf=PathNames.SpellingOn(Other,PathNames.Name(child.Path));
                var mapped=binding?.PathOn(Other)??PathNames.Child(sourceParent,leaf);
                var destBinding=await store.FindAsync(pair.PairId,written,PathNames.KeyFor(written,to),ct);
                var mappedTo=destBinding?.PathOn(Other)??PathNames.Child(destParent,binding!=null?PathNames.Name(binding.PathOn(Other)):leaf);
                var actual=written==Side.Local?new Scope(child.Path,mapped):new Scope(mapped,child.Path);
                if(await Protected(actual) || await Protected(written==Side.Local?new(to,mappedTo):new(mappedTo,to)))
                {
                    // The receiving endpoint stays; settle only a peer that already moved with the user's folder so its
                    // new name stays covered by the kept row's leg (K01). No speculative pre-mark.
                    if(binding!=null && paths.KeepCovers(written,binding.KeyOn(written))) await FollowRetainedAsync(binding,child,mapped,mappedTo);
                    return new(RemovalOutcome.Retained,child,paths.KeepCovers(written,PathNames.KeyFor(written,child.Path)) ? TextKey.FailExcludeHoldsProtected : null);
                }
                async Task<RemovalResult> CollisionOrMerge(Entry at)
                {
                    // A resumed or competing target maps to the same verified peer path as a fresh split, never a spelling guess.
                    if(child.IsFolder && at.IsFolder) return await Merge(child,at,null,mappedTo);
                    if(collide==null) return new(RemovalOutcome.Retained,child,null);
                    reading=Other;var mate=await Peer.ReadOneAsync(mappedTo,ct);reading=written;
                    var outcome=await collide(child,at,mate,binding,ct);
                    return new(outcome switch {EffectOutcome.Applied=>RemovalOutcome.Removed,EffectOutcome.Pending or EffectOutcome.Accepted=>RemovalOutcome.Pending,_=>RemovalOutcome.Retained},null,null);
                }
                var containsKeep=child.IsFolder && (paths.KeepOverlaps(written,PathNames.KeyFor(written,child.Path)) || paths.KeepOverlaps(Other,PathNames.KeyFor(Other,mapped)) || paths.KeepOverlaps(written,PathNames.KeyFor(written,to)) || paths.KeepOverlaps(Other,PathNames.KeyFor(Other,mappedTo)));
                if(containsKeep && !await SplittableAsync(Writer,child,ct)) throw new ItemFailedException(child.Path,TextKey.FailMoveSharedFolder,null);
                if(await Writer.ReadOneAsync(to,ct) is {} existing) return containsKeep && !existing.IsFolder ? new(RemovalOutcome.Retained,child,null) : await CollisionOrMerge(existing);
                if(containsKeep)
                {
                    var created=await Writer.EnsureFolderAsync(to,ct);
                    return created is {Outcome:RemovalOutcome.Published,Final:{IsFolder:true} folder} ? await Merge(child,folder,null,mappedTo) : created;
                }
                var result=await MoveAsync(child,to,CollisionOrMerge);
                if(result.Outcome==RemovalOutcome.Published && binding!=null && result.Final is {} after && after.Id==child.Id && PathNames.Same(after.Path,to))
                {
                    if(binding.IdOn(written)!=child.Id || destBinding!=null && destBinding!=binding) throw new ChangedUnderneathException(to);
                    reading=Other;var mate=await FindPeerAsync(child,binding,mapped,mappedTo);reading=written;
                    await RelinkAsync(binding,actual,after,mate,to);
                }
                return result;
            }
            catch(Exception e) when((e is ItemFailedException {Disposition:not FailureDisposition.TemporaryNoEffect} or ChangedUnderneathException or PathOccupiedException) && !ChangedUnderneathException.RootLost(pair,e))
            {
                var failedSide=(e as ChangedUnderneathException)?.FailedSide??(e as PathOccupiedException)?.CollidingSide??reading;
                var path=e switch {ChangedUnderneathException change=>change.Path,PathOccupiedException clash=>clash.Path,_=>((ItemFailedException)e).Path};
                var item=new NoticeItem(written,child.Path,child.Id);
                await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,e is ItemFailedException failure?failure.Cause:e is PathOccupiedException?TextKey.ClashNameTaken:TextKey.FailChanged,path,new([item],failedSide),DateTimeOffset.UtcNow,false),ct);
                return new(RemovalOutcome.Retained,child,null);
            }
        }

        private async Task<RemovalResult> MoveAsync(Entry child,string to,Func<Entry,Task<RemovalResult>> collision)
        {
            RemovalResult result;
            try {result=await Writer.MoveAsync(child,to,ct);}
            catch(ItemFailedException ex) when(child.IsFolder && ex.Cause==TextKey.FailDropboxTooManyFiles && ex.Disposition==FailureDisposition.Permanent) {result=new(RemovalOutcome.NoEffect,child,ex.Cause);}
            catch(PathOccupiedException ex) when(RemovalReceipts.AtTarget(ex,written,to))
            {
                var at=await Writer.ReadOneAsync(to,ct);if(at==null) throw;
                result=await collision(at);
            }
            if(!child.IsFolder || result is not {Outcome:RemovalOutcome.NoEffect,Cause:TextKey.FailDropboxTooManyFiles}) return result;
            try
            {
                var created=await Writer.EnsureFolderAsync(to,ct);
                return created is {Outcome:RemovalOutcome.Published,Final:{IsFolder:true} next}?await collision(next):created;
            }
            catch(PathOccupiedException ex) when(RemovalReceipts.AtTarget(ex,written,to))
            {
                var at=await Writer.ReadOneAsync(to,ct);if(at==null) throw new ChangedUnderneathException(to){FailedSide=written};
                return await collision(at);
            }
        }

        // Only configured KEEP content keeps the source, so the folder itself has moved. The replacement carries each KEEP
        // leg whose identity moved and detaches the written-side leg at the path it still occupies (KeepRows.Carry).
        private async Task<RemovalResult> SettleKeptAsync(Entry moved,Entry destination,SyncedEntry? kept,string destParent)
        {
            if(kept!=null && kept.IdOn(written)==moved.Id && await store.FindAsync(pair.PairId,written,PathNames.KeyFor(written,destination.Path),ct)==null)
            {
                var mate=await FindPeerAsync(moved,kept,kept.PathOn(Other),destParent);
                if(await Writer.ReadOneAsync(destination.Path,ct)!=destination || await store.FindAsync(pair.PairId,written,kept.KeyOn(written),ct)!=kept) throw new ChangedUnderneathException(destination.Path);
                // Only the moved side's descendants follow; the written side's retained rows stay where they physically are.
                await store.ProjectSubtreeAsync(pair.PairId,new(kept.LocalPath,kept.DropboxPath),written==Side.Local?new(kept.LocalPath,mate.Path):new(mate.Path,kept.DropboxPath),ct);
                await store.CommitKeepBothAsync(pair.PairId,kept,SyncedEntries.Relink(kept,written==Side.Local?destination:mate,written==Side.Dropbox?destination:mate),null,ct);
            }
            return new(RemovalOutcome.Retained,moved,TextKey.FailExcludeHoldsProtected);
        }

        private async Task<Entry> FindPeerAsync(Entry child,SyncedEntry binding,string mapped,string mappedTo)
        {
            if(await Peer.ReadByIdAsync(binding.IdOn(Other),ct) is not {InScope:true} hit || hit.Location.Entry is not {Skip:null} mate || mate.Id!=binding.IdOn(Other) || mate.IsFolder!=child.IsFolder || !(PathNames.Same(mate.Path,mapped) || PathNames.Same(mate.Path,mappedTo)) || await Peer.ReadOneAsync(mate.Path,ct)!=mate) throw new ChangedUnderneathException(mapped);
            return mate;
        }

        private async Task RelinkAsync(SyncedEntry binding,Scope actual,Entry after,Entry mate,string to)
        {
            if(await Writer.ReadOneAsync(to,ct)!=after || await store.FindAsync(pair.PairId,written,binding.KeyOn(written),ct)!=binding) throw new ChangedUnderneathException(to);
            var linked=SyncedEntries.Relink(binding,written==Side.Local?after:mate,written==Side.Dropbox?after:mate);
            var next=new Scope(linked.LocalPath,linked.DropboxPath);
            await store.CommitAsync(pair.PairId,binding,linked,null,null,ct);
            // Project once the root relink has settled, so the committed scope is live before the caller returns.
            if(binding.IsFolder) await store.ProjectSubtreeAsync(pair.PairId,new(binding.LocalPath,binding.DropboxPath),next,ct);
            await compareOldBinding(binding,actual,next,ct);
        }

        // A retained (kept) child whose peer already moved with the user's folder is settled on that one side only, so the
        // kept row's derived leg covers the new name; the retained receiving endpoint and its ID stay exactly where they are.
        private async Task FollowRetainedAsync(SyncedEntry binding,Entry child,string mapped,string mappedTo)
        {
            if(binding.PathOn(written)!=child.Path || binding.IdOn(written)!=child.Id) return;
            if(await Peer.ReadByIdAsync(binding.IdOn(Other),ct) is not {} at || at.Location.Entry is not {Skip:null} mate ||
                mate.Id!=binding.IdOn(Other) || mate.IsFolder!=child.IsFolder) return;
            // Only when the peer actually left its saved name for the observed destination.
            if(!PathNames.Same(mate.Path,mappedTo) || mate.Path==mapped) return;
            if(await Peer.ReadOneAsync(mappedTo,ct)!=mate || await Peer.ReadOneAsync(mapped,ct) is {} prior && prior.Id==mate.Id && prior.Path==mapped) return;
            var next=written==Side.Local?SyncedEntries.Relink(binding,child,mate):SyncedEntries.Relink(binding,mate,child);
            if(next.LocalPath==binding.LocalPath && next.DropboxPath==binding.DropboxPath) return;
            if(await Writer.ReadOneAsync(child.Path,ct)!=child || await store.FindAsync(pair.PairId,written,binding.KeyOn(written),ct)!=binding) throw new ChangedUnderneathException(child.Path);
            await store.FollowKeepAsync(pair.PairId,binding,next,paths.KeepCovers(Other,next.KeyOn(Other))?null:Other,ct);
        }

        private async Task<bool> Protected(Scope scope)
        {
            if(paths.CoversKey(Side.Local,PathNames.Key(scope.LocalPath)) || paths.CoversKey(Side.Dropbox,PathNames.DropboxKey(scope.DropboxPath)) || paths.HoldsNestedRoot(Side.Local,scope.LocalPath) || paths.HoldsNestedRoot(Side.Dropbox,scope.DropboxPath)) return true;
            if(pair.Exclusions.Any(ex=>!ex.Keep && PathNames.IsSelfOrUnder(ex.Path,ex.Side==Side.Local?scope.LocalPath:scope.DropboxPath))) return true;
            await foreach(var n in store.NoticesUnderAsync(pair.PairId,scope,ct))
                if(n.Cause==TextKey.InfoLinks || n.Subject.Move!=null || n.Cause is TextKey.ReadLocalFailed or TextKey.SkipUnreadable &&
                   await FolderRemoval.StillUnreadableAsync(local,n,scope,ct)) return true;
            return false;
        }
    }
}
