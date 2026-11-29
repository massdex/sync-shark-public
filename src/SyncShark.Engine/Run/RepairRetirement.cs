using Massdex.SyncShark.Engine.Executor;

namespace Massdex.SyncShark.Engine.Run;

/// <summary>Which of a Repair run's notices its scan proved retirable, and their closing.</summary>
internal sealed class RepairRetirement(RepairRun run)
{
    // A selection closes only after its row's own positive settlement or on bilateral absence, which also settle an unknown non-move outcome.
    private static bool Retirable(Notice notice)=>notice.Kind is (NoticeKind.Failure or NoticeKind.Tie or NoticeKind.NameClash) &&
        (!Notices.RequiresPositiveSettlement(notice) || notice.Cause==TextKey.FailDropboxOutcomeUnknown && notice.Subject.Move==null);

    private async Task<Scope> Footprint(Side side,string path,CancellationToken token)
    {
        var binding=await run.store.FindAsync(run.id,side,PathNames.KeyFor(side,path),token);
        var peer=binding?.PathOn(PathNames.Other(side))??await ItemSync.CounterpartAsync(run.pair,side,path,run.store,token);
        return side==Side.Local ? new Scope(path,peer) : new Scope(peer,path);
    }
    private bool CanClose(Scope f) => !run.queue.Unfinished.CoversOpenJob(f) && !run.queue.Held(f).Any() && !run.queue.CurrentScope(run.paths).Excludes(f.LocalPath,f.DropboxPath,true);
    internal async Task<Scope?> RetiringFootprint(Row raw,Notice notice,NoticeItem? member,CancellationToken token)
    {
        var (left,right)=Row.Paths(raw); var items=notice.Subject.Items;
        // The row can settle its missing bound leg, but a folder cannot settle a descendant's failure.
        var folder=raw.Local?.IsFolder==true || raw.Dropbox?.IsFolder==true || raw.Synced?.IsFolder==true;
        var current=run.physicalHop==null && notice.Kind==NoticeKind.Failure && member!=null && member==items[0] && items.Select(i=>i.Side).Distinct().Count()==items.Count &&
            (!folder || notice.Cause!=TextKey.FailRecycledLate && (PathNames.Same(notice.Path,left) || PathNames.Same(notice.Path,right))) &&
            items.All(i=>raw.EntryOn(i.Side) is {} now
                ? now.Skip==null && PathNames.Same(now.Path,i.Path) && (now.Id==i.Id || i.Id.Length==0 && notice.Cause is (TextKey.ReadLocalFailed or TextKey.ReadDropboxFailed))
                : i.Id.Length!=0 && notice.Cause!=TextKey.FailRecycledLate && raw.Synced is {} bound && bound.IdOn(i.Side)==i.Id && PathNames.Same(bound.PathOn(i.Side),i.Path));
        if(Retirable(notice) && !notice.Ignored && !notice.Dismissed && !raw.CounterpartElsewhere && !raw.Ambiguous && raw.Context.CompleteInventory &&
            (current || notice.Cause!=TextKey.FailRecycledLate && (member==null ? items.Count==0 : items.Count==1 && items[0]==member || // a late child's bin warning retires only when its own file is live on this row
                // Every member of a multi-member notice sits on this bilaterally absent row.
                items.Count>1 && raw.Local==null && raw.Dropbox==null && items.Contains(member) && items.All(i=>PathNames.Same(i.Path,i.Side==Side.Local?left:right)))))
        {
            var footprint=await Footprint(member?.Side??notice.Subject.Incoming??Side.Local,member?.Path??notice.Path,token);
            if(PathNames.Same(left,footprint.LocalPath) && PathNames.Same(right,footprint.DropboxPath) && CanClose(footprint) &&
                !run.store.ScanTouched(run.id,run.scan,Side.Local,left,raw.IsFolder()) && !run.store.ScanTouched(run.id,run.scan,Side.Dropbox,right,raw.IsFolder()) &&
                (current || raw.Local==null && raw.Dropbox==null || member!=null && notice.Kind!=NoticeKind.Tie && raw.EntryOn(member.Side) is {Skip:null} currentMember && currentMember.Id!=member.Id && raw.EntryOn(PathNames.Other(member.Side))==null))
            {
                return footprint;
            }
        }
        return null;
    }
    internal async Task CloseSelected(List<(Scope Footprint,Notice Notice)> selectedNotices,CancellationToken token)
    {
        // An armed removal is the pair's pending note; a snapshot: a removal armed after this read by work outside this row's queue claim is not seen (deferred).
        var armed=(await run.store.ArmedAsync(run.id,token))?.Victim.Proof.Expected.Path;
        foreach(var (footprint,notice) in selectedNotices)
            if(CanClose(footprint) && (armed==null || !PathNames.IsSelfOrUnder(armed,footprint.LocalPath) && !PathNames.IsSelfOrUnder(footprint.LocalPath,armed))) await new Notices().CloseAsync(run.store,run.id,notice,token,()=>CanClose(footprint)); // job, held input and scope re-decided inside the close transaction
    }
}
