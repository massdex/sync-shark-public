namespace Massdex.SyncShark.Engine.Executor;

/// <summary>One selected folder removal: gather protected paths, acquire the inventory once, then remove, split or keep under that evidence.</summary>
internal sealed class FolderRemoval(PairConfig pair,PathScope paths,Entry folder,SyncedEntry? binding,Side deleting,ActionKind origin,ISide local,ISide dropbox,ISide target,ISide peer,Scope scope,IStore store,Func<Scope,IEnumerable<Change>> heldInput,Func<Scope,Side,Recovery.Folder,CancellationToken,Task> populate,Func<SyncedEntry?,Scope,Scope?,CancellationToken,Task> compareOldBinding,CancellationToken ct,bool splitSelected,Row? covered,Func<Scope,Side,Entry,CancellationToken,Task<EffectOutcome>>? resolveConflict,bool userSelected,TimeProvider clock)
{
    private readonly PrefixSet protectedPaths=new();
    private bool inventoried; // the acquisition below has read the whole tree before any effect
    private Dictionary<string,Entry>? frozen;
    private Dictionary<string,int>? frozenChildren;
    private bool cleanCoverage;
    private readonly List<Notice?> custody=[]; // identified edits' PutBacks and unlisted directories' bin warnings: built by the acquisition, saved just before their recycle (Id set), null once handled
    private readonly Dictionary<string,List<int>> custodyUnder=new(PathNames.Comparer); // each custody slot under its own key and every ancestor key in the folder: a branch reads only its own slots
    private readonly HashSet<string> moving=new(StringComparer.Ordinal); // PC identities of unconfirmed moves under the scope: a receiving-side change kept wherever the acquisition finds it
    private readonly List<Change> replacedEdits=[]; // identified edits under a replaced PC folder, handed to the conflict owner with the held reports
    private readonly Dictionary<(Side,string),List<Notice>> tokens=[]; // closable notices read by the protection pass before any effect, keyed by their first member

    /// <summary>Protect, acquire, hand off a replaced parent's held edits, then remove.</summary>
    internal async Task<RemovalResult> RunAsync()
    {
        if(await ProtectedPathsAsync() is {} refused) return refused;
        if(await FreezeAsync() is {} unreadable) return unreadable;
        if(!userSelected && origin==ActionKind.ReplaceKind && await HandOffAsync() is {} handed) return handed;
        return await Remove(folder,binding);
    }

    private async Task Protect(Side side,string path)
    {
        var projected=side==deleting ? path : await FolderDelete.MapAsync(pair,store,side,path,ct);
        protectedPaths.Add(PathNames.KeyFor(deleting,projected));
        if(side!=deleting)
            await foreach(var row in store.DescendantsAsync(pair.PairId,side,PathNames.KeyFor(side,path),ct))
                if(PathNames.IsSelfOrUnder(row.PathOn(deleting),folder.Path)) protectedPaths.Add(row.KeyOn(deleting));
    }

    // Exclusions, nested roots, notice subjects and the children a reused peer folder still holds survive the removal.
    private async Task<RemovalResult?> ProtectedPathsAsync()
    {
        foreach(var ex in pair.Exclusions) if(paths.CoversKey(ex.Side,PathNames.KeyFor(ex.Side,ex.Path))) await Protect(ex.Side,ex.Path);
        foreach(var side in new[]{Side.Local,Side.Dropbox}) foreach(var root in paths.NestedRoots(side)) await Protect(side,root);
        await foreach(var n in store.NoticesUnderAsync(pair.PairId,scope,ct))
        {
            if(ItemSync.Closable(n) && n.Subject.Items[0] is var first) { var at=(first.Side,PathNames.KeyFor(first.Side,first.Path)); (tokens.TryGetValue(at,out var bucket)?bucket:tokens[at]=[]).Add(n); }
            if(n.Cause==TextKey.InfoLinks || n.Kind==NoticeKind.PutBack)
                foreach(var item in n.Subject.Items) await Protect(item.Side,item.Path);
            // A PC move not yet confirmed on Dropbox is a change on the PC: a PC removal keeps that identity wherever it is, never the names the move recorded.
            // On a Dropbox removal it is the deleting side's own move, so its arrival is kept only by its content (BindingAsync).
            if(n.Subject.Move!=null && deleting==Side.Local) foreach(var item in n.Subject.Items) if(item.Side==Side.Local && item.Id.Length!=0) moving.Add(item.Id);
        }
        if(!userSelected && binding!=null && !pair.Exclusions.Any(ex=>!ex.Keep && ex.Side==deleting && PathNames.Same(ex.Path,folder.Path)) && await peer.ReadOneAsync(binding.PathOn(peer.Side),ct) is {IsFolder:true} reused && origin is ActionKind.DeleteLocal or ActionKind.DeleteDropbox)
        {
            if(reused.Id==binding.IdOn(peer.Side)) return new(RemovalOutcome.Retained,folder,null);
            await foreach(var row in peer.ReadAllAsync(reused.Path,new(true,true),ct))
            {
                if(row.Entry is not {} entry) continue;
                var child=await store.FindAsync(pair.PairId,peer.Side,PathNames.KeyFor(peer.Side,row.Path),ct);
                if(child!=null && child.IdOn(peer.Side)==entry.Id) protectedPaths.Add(child.KeyOn(deleting));
            }
        }
        return null;
    }

    // An open PC read notice vetoes a folder merge over the scope unless its failed PC name (the notice path) is under the
    // scope's PC path and is now absent or a readable unskipped file. A folder, a name outside the scope or any read error keeps the veto.
    internal static async Task<bool> StillUnreadableAsync(ISide local,Notice n,Scope scope,CancellationToken ct)
    {
        if(!PathNames.IsSelfOrUnder(n.Path,scope.LocalPath)) return true;
        try
        {
            if(await local.ReadOneAsync(n.Path,ct) is not {} now) return false;
            return now.IsFolder || now.Skip!=null || !ContentHash.IsValid(await local.ContentHashAsync(now,ct));
        }
        catch(Exception e) when(e is ItemFailedException or ChangedUnderneathException or InventoryIncompleteException) {return true;}
    }

    // Acquire once before mutation. An unreadable item is a bug reported by its own notice, never a hold on the delete.
    private async Task<RemovalResult?> FreezeAsync(bool split=false)
    {
        frozen=userSelected?new(PathNames.Comparer):null;
        frozenChildren=userSelected?new(PathNames.Comparer):null;
        cleanCoverage=!userSelected && covered is {Context:{CompleteInventory:true,ProtectedContents:false,UnreadableCause:null}} && covered.Synced==binding && covered.EntryOn(deleting)==folder && covered.EntryOn(peer.Side)==null && !protectedPaths.Overlaps(PathNames.Key(folder.Path));
        // An automatic folder delete keeps each child changed on this, the receiving, side since the sync: it reads that side's live tree, never the deleting side's reports.
        inventoried=split || !cleanCoverage && (userSelected || splitSelected || deleting==Side.Local || origin==ActionKind.DeleteDropbox || protectedPaths.Overlaps(PathNames.Key(folder.Path)));
        if(inventoried)
        {
            await foreach(var row in target.ReadAllAsync(folder.Path,new(true,true),ct))
            {
                if(row.Entry is null || row.Entry.Skip==nameof(TextKey.SkipUnreadable)) await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,deleting==Side.Local?TextKey.ReadLocalFailed:TextKey.ReadDropboxFailed,row.Path,new([new(deleting,row.Path,row.Entry?.Id??string.Empty)],deleting),DateTimeOffset.UtcNow,false),ct);
                // A selected removal deletes only the exact tree it acquired: a row, or a directory the native walk reports again as SkipUnreadable because its subtree was not listed, refuses it.
                if(row.Entry is not {} child || frozen!=null && child is {IsFolder:true,Skip:nameof(TextKey.SkipUnreadable)}) return new(RemovalOutcome.Retained,folder,TextKey.ReadLocalFailed);
                if(frozen!=null)
                {
                    frozen.Add(PathNames.KeyFor(deleting,row.Path),child);
                    var parent=PathNames.KeyFor(deleting,PathNames.Parent(row.Path));frozenChildren![parent]=frozenChildren!.GetValueOrDefault(parent)+1;
                }
                if(child.Skip==nameof(TextKey.SkipLink) || moving.Contains(child.Id)) await Protect(deleting,row.Path);
                else if(userSelected || child.IsFolder && child.Skip!=nameof(TextKey.SkipUnreadable)) continue;
                else if(deleting==Side.Local && origin is ActionKind.DeleteLocal or ActionKind.ReplaceKind)
                {
                    // A directory the walk could not list goes to the bin unchecked: its warning outlives the read failure.
                    if(child.IsFolder) Hold(new(0,NoticeKind.Failure,TextKey.RecycleUnchecked,row.Path,new([new(Side.Local,row.Path,child.Id)],Side.Local),DateTimeOffset.UtcNow,false));
                    // Edit beats delete: a bound in-scope PC file that differs from its record is identified here, before any effect.
                    else if(child.Skip is null or nameof(TextKey.SkipUnreadable) && await store.FindAsync(pair.PairId,deleting,PathNames.KeyFor(deleting,row.Path),ct) is {} record && !paths.Excludes(row.Path,record.DropboxPath,false) && record.LocalId==child.Id && (record.LocalSize!=child.Size || record.LocalModifiedTicks!=child.Modified.UtcTicks))
                    {
                        if(origin==ActionKind.ReplaceKind) replacedEdits.Add(new(Side.Local,ChangeKind.Changed,row.Path,null,child.Id,child,true,false));
                        else Hold(new(0,NoticeKind.PutBack,TextKey.RetryRecoveryRequired,row.Path,new([new(Side.Local,row.Path,child.Id)],Side.Local),DateTimeOffset.UtcNow,false));
                    }
                }
                // Edit beats delete on Dropbox: a bound file whose listed digest is not the synced one stays live; unsynced content goes with the folder.
                else if(deleting==Side.Dropbox && origin==ActionKind.DeleteDropbox && !child.IsFolder && await BindingAsync(row.Path,child.Id) is {} record && !Unchanged(record,child)) await Protect(deleting,row.Path);
            }
        }
        return null;
    }

    private void Hold(Notice n)
    {
        custody.Add(n);
        for(var at=n.Path;;at=PathNames.Parent(at))
        {
            var k=PathNames.KeyFor(deleting,at); (custodyUnder.TryGetValue(k,out var slots)?slots:custodyUnder[k]=[]).Add(custody.Count-1);
            if(at.Length<=folder.Path.Length) break;
        }
    }

    // A listed Dropbox file's binding: at its path with its id, else by its id (the arrival of a move not yet confirmed); another file at a bound name is unsynced.
    private async Task<SyncedEntry?> BindingAsync(string path,string id)
    {
        if(await store.FindAsync(pair.PairId,Side.Dropbox,PathNames.DropboxKey(path),ct) is {} at) return at.IdOn(Side.Dropbox)==id?at:null;
        await foreach(var moved in store.ByIdAsync(pair.PairId,Side.Dropbox,id,ct)) return moved;
        return null;
    }

    // A listed Dropbox file is the synced version only with the bound id and digest; the delete's revision guard covers only the listed revision.
    private static bool Unchanged(SyncedEntry saved,Entry listed)=>saved.IdOn(Side.Dropbox)==listed.Id && ContentHash.IsValid(listed.ContentHash) && string.Equals(listed.ContentHash,saved.DropboxContentHash,StringComparison.OrdinalIgnoreCase);

    // The conflict owner may move either version. Never continue the stale parent replacement after handing it off.
    private async Task<RemovalResult?> HandOffAsync()
    {
        var capturedAt=DateTimeOffset.UtcNow;
        var before=heldInput(scope).Concat(replacedEdits);
        if(!before.Any(c=>c.Kind!=ChangeKind.Deleted && c.Side==deleting && c.Path!=null && PathNames.IsSelfOrUnder(c.Path,folder.Path))) return null;
        var applied=await HeldRecovery.RecoverHeldAsync(pair,scope,deleting,local,dropbox,store,_=>before,populate,ct,preRemoval:true,capturedAt:capturedAt,origin:origin,resolveConflict:resolveConflict);
        return new(RemovalOutcome.Retained,folder,applied?null:TextKey.FailReplacementRetained);
    }

    // Remove one entry of the selected tree; a partially protected or oversized folder is removed child by child.
    private async Task<RemovalResult> Remove(Entry entry,SyncedEntry? saved)
    {
        var key=PathNames.KeyFor(deleting,entry.Path);
        bool partial=false;
        if(protectedPaths.Keys.Any() || entry.Skip!=null)
        {
            if(entry.Skip==nameof(TextKey.SkipUnreadable)) await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,deleting==Side.Local?TextKey.ReadLocalFailed:TextKey.ReadDropboxFailed,entry.Path,new([new(deleting,entry.Path,entry.Id)],deleting),DateTimeOffset.UtcNow,false),ct);
            var verdict=Planner.FolderDeletes.Classify(protectedPaths.Covers(key),false,entry.Skip==nameof(TextKey.SkipLink),false);
            partial=!Planner.FolderDeletes.SelectBranch(verdict,protectedPaths.Overlaps(key),false);
            // Kept like a kept-only partial: exclusions, nested roots and links are expected and raise no notice.
            if(verdict==Planner.FolderDeletes.FolderVerdict.Survives && origin is ActionKind.DeleteLocal or ActionKind.DeleteDropbox) return new(RemovalOutcome.Retained,entry,TextKey.FailExcludeHoldsProtected);
            if(verdict==Planner.FolderDeletes.FolderVerdict.Survives || partial && origin==ActionKind.ReplaceKind) return new(RemovalOutcome.Retained,entry,TextKey.FailReplacementRetained);
        }
        RemovalSelection? selection=null;
        if(deleting==Side.Local)
        {
            if(await RemovalReceipts.NamedAsync(local,entry,paths,ct) is not {} named) return new(RemovalOutcome.Unknown,entry,TextKey.FailChanged);
            var volume=named.Domain;
            if(pair.Roots!=null && pair.Roots.LocalVolumeKey()!=volume) return new(RemovalOutcome.Unknown,entry,TextKey.RootLocalIdentityChanged);
            selection=new(new(entry,volume,entry.IsFolder || entry.Skip!=null?null:await local.ContentHashAsync(entry,ct)),saved); // a skipped file is removed by identity and metadata, as inside a whole-folder recycle
            // The split already proves each file's exact digest: a bound child whose metadata matched its record but whose digest differs is an identified edit too.
            if(!userSelected && origin==ActionKind.DeleteLocal && !entry.IsFolder && saved?.LocalId==entry.Id && saved.LocalSize==entry.Size && saved.LocalModifiedTicks==entry.Modified.UtcTicks && !paths.Excludes(entry.Path,saved.DropboxPath,false) && selection.Proof.ContentHash is {} digest && ContentHash.IsValid(digest) && digest!=saved.DropboxContentHash) Hold(new(0,NoticeKind.PutBack,TextKey.RetryRecoveryRequired,entry.Path,new([new(Side.Local,entry.Path,entry.Id)],Side.Local),DateTimeOffset.UtcNow,false));
        }
        // Each split Dropbox file is compared with its binding at its own delete: a bound version changed since the acquisition stays live as
        // protected content, and an unreadable one too, since its delete has no revision to guard.
        else if(!userSelected && origin==ActionKind.DeleteDropbox && entry!=folder && !entry.IsFolder && (entry.Skip!=null || saved?.IdOn(Side.Dropbox)==entry.Id && !Unchanged(saved,entry))) {protectedPaths.Add(key);return new(RemovalOutcome.Retained,entry,TextKey.FailExcludeHoldsProtected);}
        var splitRoot=splitSelected && entry==folder;
        string? cursor=null;
        RemovalResult removal;
        try {if(partial || splitRoot) removal=new(RemovalOutcome.Retained,entry,null); else (removal,cursor)=await DeleteSelected(entry,key,selection);}
        catch(ItemFailedException e) when(entry.IsFolder && e.Cause==TextKey.FailDropboxTooManyFiles && e.Disposition==FailureDisposition.Permanent) {removal=new(RemovalOutcome.NoEffect,entry,e.Cause);}
        if(partial || splitRoot || removal is {Outcome:RemovalOutcome.NoEffect,Cause:TextKey.FailDropboxTooManyFiles} && entry.IsFolder && origin is (ActionKind.DeleteLocal or ActionKind.DeleteDropbox))
        {
            if(!inventoried && await FreezeAsync(split:true) is {} unread) return unread; // a too-many-files split deletes no child before the whole-tree acquisition a saved split makes
            partial|=protectedPaths.Overlaps(key); // the acquisition may protect changed content
            if(await SplitAsync(entry,partial) is {} unsettled) return unsettled;
            if(partial) return removal with {Outcome=RemovalOutcome.Retained,Cause=TextKey.FailExcludeHoldsProtected}; // every removable child is gone; only protected content keeps the folder
            (removal,cursor)=await DeleteSelected(entry,key,selection);
        }
        return await SettleAsync(entry,saved,key,selection,removal,cursor);
    }

    // Remove each child first; any unsettled child keeps the parent.
    private async Task<RemovalResult?> SplitAsync(Entry entry,bool partial)
    {
        RemovalResult? unsettled=null;ItemFailedException? deferred=null;
        await foreach(var row in target.ReadAllAsync(entry.Path,new(false,true),ct))
        {
            if(row.Entry is not {} child) throw new InventoryIncompleteException(row.Path,null); // after sibling effects: the input stays queued and replays, and its acquisition reports the failure
            try
            {
                if(frozen!=null && frozen.GetValueOrDefault(PathNames.KeyFor(deleting,child.Path))!=child) return new(RemovalOutcome.Retained,entry,TextKey.FailChanged);
                var part=await Remove(child,await store.FindAsync(pair.PairId,deleting,PathNames.KeyFor(deleting,child.Path),ct));
                if(part.Outcome is RemovalOutcome.Unknown or RemovalOutcome.Pending) return part; // an unresolved child outranks any sibling refusal
                if(part.Outcome!=RemovalOutcome.Removed && !(partial && part.Outcome==RemovalOutcome.Retained && protectedPaths.Overlaps(PathNames.KeyFor(deleting,child.Path)))) unsettled??=part;
            }
            catch(ItemFailedException wait) when(wait.Disposition==FailureDisposition.TemporaryNoEffect) {deferred=ItemFailedException.Later(deferred,wait,clock);}
            catch(ItemFailedException unknown) when(unknown.Disposition==FailureDisposition.UnknownEffect)
            {
                return new(RemovalOutcome.Unknown,child,deleting==Side.Dropbox?TextKey.FailDropboxOutcomeUnknown:unknown.Cause){Provider=unknown.Provider}; // an unresolved child send, never a plain refusal
            }
            catch(ItemFailedException error)
            {
                await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,error.Cause,child.Path,new([new(deleting,child.Path,child.Id)],deleting),DateTimeOffset.UtcNow,false),ct);
                unsettled??=new(RemovalOutcome.Retained,entry,error.Cause){Provider=error.Provider};
            }
        }
        if(deferred!=null) throw deferred;
        if(unsettled!=null) return new(RemovalOutcome.Retained,entry,unsettled.Cause){Provider=unsettled.Provider};
        return null;
    }

    // Delete only the exact acquired tree; the Dropbox window starts at the returned cursor.
    private async Task<(RemovalResult Removal,string? Cursor)> DeleteSelected(Entry entry,string key,RemovalSelection? selection)
    {
        string? cursor=null;
        if(frozen!=null)
        {
            if(deleting==Side.Dropbox && (cursor=(await dropbox.BoundaryAsync(ct)).Cursor) is not {Length:>0}) return (new(RemovalOutcome.Retained,entry,TextKey.FailChanged),cursor);
            if(await target.ReadOneAsync(entry.Path,ct)!=entry) return (new(RemovalOutcome.Retained,entry,TextKey.FailChanged),cursor);
            if(entry.IsFolder)
            {
                var counts=new Dictionary<string,int>(PathNames.Comparer){[key]=0};
                await foreach(var row in target.ReadAllAsync(entry.Path,new(true,true),ct))
                {
                    var childKey=PathNames.KeyFor(deleting,row.Path);
                    if(row.Entry==null || frozen.GetValueOrDefault(childKey)!=row.Entry) return (new(RemovalOutcome.Retained,entry,TextKey.FailChanged),cursor);
                    var parent=PathNames.KeyFor(deleting,PathNames.Parent(row.Path)); counts[parent]=counts.GetValueOrDefault(parent)+1;
                    if(row.Entry.IsFolder) counts.TryAdd(childKey,0);
                }
                if(counts.Any(x=>frozenChildren!.GetValueOrDefault(x.Key)!=x.Value)) return (new(RemovalOutcome.Retained,entry,TextKey.FailChanged),cursor);
            }
        }
        // Edit beats delete: each identified edit's PutBack is saved before the recycle; recovery and Retry consume it, and any failure leaves it open.
        if(custodyUnder.TryGetValue(key,out var slots)) foreach(var i in slots) if(custody[i] is {Id:0} n) custody[i]=await store.SaveNoticeAsync(pair.PairId,n,ct);
        try {return (deleting==Side.Dropbox?await target.DeleteAsync(entry,null,origin,ct):await target.DeleteAsync(entry,selection,ct),cursor);}
        catch(Exception) when(!ct.IsCancellationRequested && selection!=null)
        {
            if((await store.ArmedAsync(pair.PairId,ct))?.Victim!=selection) await PutBacksAsync(key,false); // refused before arming: nothing was sent, so these edits are still live
            throw;
        }
    }

    // A wrong bin occupant is put back; only a proved removal goes on to settlement.
    private async Task<RemovalResult> SettleAsync(Entry entry,SyncedEntry? saved,string key,RemovalSelection? selection,RemovalResult removal,string? cursor)
    {
        if(removal.RecycledVictim is {} victim && selection!=null && victim.Domain==selection.Proof.VolumeId && (victim.Entry.Id!=entry.Id || removal.Outcome==RemovalOutcome.Retained && ContentHash.IsValid(victim.Entry.ContentHash) && victim.Entry.ContentHash!=selection.Proof.ContentHash))
        {
            var subject=new Scope(entry.Path,saved?.DropboxPath??entry.Path);
            var restored=await HeldRecovery.PutBackSubstituteAsync(pair,subject,victim,local,dropbox,store,populate,ct);
            if(restored) {await store.DisarmAsync(pair.PairId,selection,null,ct);await PutBacksAsync(key,false);}
            return removal with {Outcome=restored?RemovalOutcome.WrongRestored:RemovalOutcome.Unknown};
        }
        if(removal.Outcome!=RemovalOutcome.Removed)
        {
            if(removal.Outcome==RemovalOutcome.NoEffect && selection!=null) await store.DisarmAsync(pair.PairId,selection,null,ct);
            if(removal.Outcome is RemovalOutcome.NoEffect or RemovalOutcome.Pending) await PutBacksAsync(key,false); // nothing was recycled; any other outcome keeps them open
            return removal;
        }
        var suffix=entry.Path[folder.Path.Length..]; var footprint=new Scope(saved?.LocalPath??scope.LocalPath+suffix,saved?.DropboxPath??scope.DropboxPath+suffix);
        // The launch checker recovers the whole split only after its post-effect capture.
        if(splitSelected && deleting==Side.Dropbox && origin==ActionKind.DeleteDropbox) return removal;
        var receiptEntry=removal.Reply is JobReply.Terminal {Members:[({Skip:null} hit,null,null)],AbsentOrdinals.Count:0} && hit.Id==entry.Id && hit.IsFolder==entry.IsFolder?hit:null;
        bool uncertain=deleting==Side.Dropbox && (receiptEntry==null || !PathNames.Same(receiptEntry.Path,entry.Path));
        var capturedAt=DateTimeOffset.UtcNow;
        IEnumerable<Change> reports=userSelected?[]:heldInput(footprint);
        if(frozen!=null)
        {
            if(deleting==Side.Local && entry.IsFolder && await RecycledLateAsync(entry,selection,removal,frozen) is {} late) return late;
            if(deleting==Side.Dropbox)
            {
                capturedAt=DateTimeOffset.UtcNow;
                if(await DropboxEditsAsync(entry,receiptEntry,cursor,capturedAt,frozen) is not {} edits) return new(RemovalOutcome.Unknown,null,TextKey.FailChanged);
                reports=edits;
            }
        }
        // A later held delete must supersede a receipt, not be overwritten by it.
        if(!userSelected && removal.Recycled!=null && !cleanCoverage && origin is (ActionKind.MoveLocal or ActionKind.MoveDropbox)) reports=(await ArrivalsAsync(entry,removal.Recycled)).Concat(reports);
        if(uncertain) return removal with {Outcome=RemovalOutcome.Unknown,Cause=TextKey.FailDropboxOutcomeUnknown};
        var held=await HeldRecovery.RecoverHeldAsync(pair,footprint,deleting,local,dropbox,store,_=>reports,populate,ct,capturedAt:capturedAt,origin:origin,resolveConflict:resolveConflict,selectedCloudWindow:frozen!=null && deleting==Side.Dropbox);
        await PutBacksAsync(key,true);
        if(!held) return new(RemovalOutcome.Retained,null,TextKey.RetryRecoveryRequired);
        return await RetireAsync(entry,saved,key,selection,removal,footprint);
    }

    // Each saved custody notice under the key is handled once: closed when nothing was recycled; once recycled a bin warning stays and a PutBack is retried as its own Retry would be while still open (no item lock: this removal holds the tree).
    private async Task PutBacksAsync(string key,bool recycled)
    {
        if(custodyUnder.TryGetValue(key,out var slots)) foreach(var i in slots) if(custody[i] is {Id:not 0} n)
        {
            custody[i]=null;
            if(!recycled) await store.CloseNoticeAsync(pair.PairId,n,ct);
            else if(n.Kind==NoticeKind.PutBack && await store.NoticeAsync(pair.PairId,n.Id,ct) is {} open && open.Matches(n)) await HeldRecovery.RecoverHeldAsync(pair,new(n.Path,await FolderDelete.MapAsync(pair,store,Side.Local,n.Path,ct)),Side.Local,local,dropbox,store,heldInput,populate,ct,n,resolveConflict:resolveConflict);
        }
    }
    // A recycled folder's receipt must name the selection; every item that arrived after acquisition is reported.
    private async Task<RemovalResult?> RecycledLateAsync(Entry entry,RemovalSelection? selection,RemovalResult removal,Dictionary<string,Entry> acquired)
    {
        if(removal.RecycledVictim is not {} receipt || receipt.Domain!=selection?.Proof.VolumeId || receipt.Entry.Id!=entry.Id || !receipt.Entry.IsFolder || removal.Recycled==null) return new(RemovalOutcome.Unknown,null,TextKey.RecycleUnchecked);
        try
        {
            await foreach(var row in removal.Recycled.WithCancellation(ct))
            {
                if(row.Entry is not {} item || item.Skip==nameof(TextKey.SkipUnreadable)) throw new ItemFailedException(row.Path,TextKey.RecycleUnchecked,null); // the PC receipt's own contract (LocalRecovery)
                if(acquired.GetValueOrDefault(PathNames.Key(row.Path))!=item)
                    await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.FailRecycledLate,row.Path,new([new(deleting,row.Path,item.Id)],deleting),DateTimeOffset.UtcNow,false),ct);
            }
        }
        catch(ItemFailedException unread) when(unread.Cause==TextKey.RecycleUnchecked) { await Unfinished.Unchecked(store,pair,entry,ct); } // the folder is removed; its unread rest is the user's bin check, warned on the folder itself
        return null;
    }

    // Edits inside the selected Dropbox window stay held, each with its exact PutBack version. Null: the window was not read whole.
    private async Task<IEnumerable<Change>?> DropboxEditsAsync(Entry entry,Entry? receiptEntry,string? cursor,DateTimeOffset capturedAt,Dictionary<string,Entry> acquired)
    {
        var end=await dropbox.BoundaryAsync(ct);if(end.Cursor is not {Length:>0} || cursor==null) return null;
        var actualRoot=receiptEntry?.Path;
        var edits=new Dictionary<string,Change>(PathNames.Comparer);
        while(cursor!=end.Cursor)
        {
            var page=await dropbox.ReadChangesAsync(cursor,null,end,ct);
            if(page.ContinuityLost || !page.CaughtUp && (page.Cursor==null || page.Cursor==cursor)) return null;
            foreach(var change in page.Changes)
            {
                if(change.Path is not {} path || !(PathNames.IsSelfOrUnder(path,entry.Path) || actualRoot!=null && !Path.IsPathRooted(actualRoot) && !paths.Excludes(null,path,false) && PathNames.IsSelfOrUnder(path,actualRoot)) || change.Kind==ChangeKind.Deleted) continue;
                edits[PathNames.DropboxKey(path)]=change;
            }
            if(page.CaughtUp) break;
            cursor=page.Cursor;
        }
        var reports=edits.Values.Where(change=>change.Observed is not {} observed ||
            (PathNames.Same(observed.Path,entry.Path)?entry:acquired.GetValueOrDefault(PathNames.DropboxKey(observed.Path)))!=observed);
        foreach(var change in reports)
        {
            if(change.Observed is not {IsFolder:false,Skip:null} v || change.Id!=v.Id || !PathNames.Same(change.Path,v.Path) || string.IsNullOrEmpty(v.Revision) || !ContentHash.IsValid(v.ContentHash) || pair.Roots?.Dropbox.RootNamespaceId is not {Length:>0} ns) continue;
            Notice? prior=null;
            await foreach(var n in store.NoticesAtAsync(pair.PairId,PathNames.DropboxKey(v.Path),ct)) if(n.Kind==NoticeKind.PutBack){prior=n;break;}
            var subject=new IssueSubject([new(Side.Dropbox,v.Path,v.Id)],Side.Dropbox){DropboxVersion=new(ns,PathNames.RootedDropboxPath(pair.DropboxRoot,v.Path),v)};
            if(prior?.Subject.DropboxVersion!=subject.DropboxVersion) await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.PutBack,TextKey.RetryRecoveryRequired,v.Path,subject,capturedAt,false),ct);
        }
        return reports;
    }

    // A moved tree's recycled children that differ from their records arrive as Local changes.
    private async Task<List<Change>> ArrivalsAsync(Entry folder,IAsyncEnumerable<Listed> recycled)
    {
        var arrivals=new List<Change>();
        try
        {
            await foreach(var row in recycled.WithCancellation(ct))
            {
                if(row.Entry is not {Skip:null} child) continue;
                var record=await store.FindAsync(pair.PairId,Side.Local,PathNames.Key(row.Path),ct);
                if(record==null || record.LocalId==child.Id && !child.IsFolder && (record.LocalSize!=child.Size || record.LocalModifiedTicks!=child.Modified.UtcTicks || ContentHash.IsValid(child.ContentHash) && child.ContentHash!=record.DropboxContentHash))
                    arrivals.Add(new(Side.Local,ChangeKind.Changed,row.Path,null,child.Id,child,true,false));
            }
        }
        catch(ItemFailedException unread) when(unread.Cause==TextKey.RecycleUnchecked) { await Unfinished.Unchecked(store,pair,folder,ct); } // as RecycledLateAsync: every readable row still arrives
        return arrivals;
    }

    // Only after held reports are recovered is the binding retired and the selection disarmed.
    private async Task<RemovalResult> RetireAsync(Entry entry,SyncedEntry? saved,string key,RemovalSelection? selection,RemovalResult removal,Scope footprint)
    {
        if(frozen?.Remove(key)==true) frozenChildren![PathNames.KeyFor(deleting,PathNames.Parent(entry.Path))]--;
        if(saved!=null)
        {
            await compareOldBinding(saved,footprint,footprint,ct);
            // Effects owns its root commit; direct and recursive deletes have no outer writer.
            if(origin is (ActionKind.DeleteLocal or ActionKind.DeleteDropbox) && (entry!=folder || covered==null && !splitSelected) && await store.FindAsync(pair.PairId,deleting,saved.KeyOn(deleting),ct)==saved)
                await store.CommitAsync(pair.PairId,saved,null,null,null,ct,closing:tokens.Count==0?null:([..new[]{Side.Local,Side.Dropbox}.SelectMany(s=>tokens.GetValueOrDefault((s,saved.KeyOn(s)))??[]).Where(n=>ItemSync.Exact(n,saved))],()=>!heldInput(footprint).Any())); // the removed item's own earlier failures close in its removal commit unless a report arrived after the recovered cohort
        }
        if(selection!=null) await store.DisarmAsync(pair.PairId,selection,null,ct);
        return removal;
    }
}
