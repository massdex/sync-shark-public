using K = SyncShark.Core.Contracts.PairActivityKind;

namespace SyncShark.Core.Contracts;

public sealed partial class PairActivitySlot
{
    private readonly record struct Boundary(OperationScope? Scope,K? Kind,Side? ReadSide,Side? WriteSide,string? ReadPath,string? WritePath,
        string? Folder,int? Page,long? Count,long? Total,DateTimeOffset? Due,string? Reason,PairActivityInfo? Attempt);

    private (K Kind,string? Path,TextKey? Reason) Item => ItemPath!=null ? (ItemKind,ItemPath,itemReason) : (shownKind,shownPath,shownReason);

    private Boundary Select(out PairActivityInfo? fact) {
        OperationScope? scope=null;
        K? scan=null;
        if(Wait is {Kind:K.WaitForDropbox}) fact=Wait;
        else if(Visible is {} op) { scope=op; fact=op.Fact; }
        else if(Phase is {Kind:K.Compare or K.Apply}) fact=Phase;
        else if(Wait is {Kind:K.WaitForRetry} && (Phase?.Kind==K.WaitForObservations || remoteReads>0)) fact=Wait;
        else if(localReads>0 || remoteReads>0) { scan=localReads<=0 ? K.CheckRemote : remoteReads<=0 ? K.ReadLocal : K.ReadBoth; fact=null; }
        else fact=Wait ?? Phase;
        var kind=scan ?? fact?.Kind;
        if(kind==null) return default;
        var read=scan switch { K.CheckRemote=>Side.Remote,K.ReadLocal=>Side.Local,_=>fact?.ReadSide };
        if(kind==K.WaitForDropbox && localReads>0) read=Side.Local;
        var path=fact?.ReadPath; var write=fact?.WritePath;
        var (itemKind,itemPath,_)=Item;
        if(itemPath!=null && (kind==itemKind || kind==K.ReadBoth && itemKind is K.CheckRemote or K.ReadLocal))
            if(itemKind==K.Record) write=itemPath; else path=itemPath;
        long? count=scan==null ? Phase?.ProcessedChanges
            : localReads>0 ? RepairFolder==null ? JournalItems : attempt!.RepairLocalRows : null;
        return new(scope,kind,read,fact?.WriteSide,path,write,RepairFolder ?? fact?.RepairFolder,
            scan!=null && remoteReads>0 ? ListingOrdinal : fact?.DropboxPage,count,scan==null ? Phase?.PlannedChanges : null,
            fact?.RetryAtUtc,fact?.WaitReason,attempt);
    }

    /// <summary>Whether a file with this operation belongs to the displayed activity kind.</summary>
    public static bool Carries(K kind,Op op) => op==Op.Upload ? kind==K.Upload : kind==K.Download;

    internal PairActivityInfo? Read() {
        lock(this) {
            var visible=Select(out var fact);
            if(visible.Kind is not {} kind) return null;
            if(fact==null) return WithAttempt(new(kind,visible.ReadSide,ReadPath:visible.ReadPath,DropboxPage:visible.Page,
                ItemCount:visible.Count,RepairFolder:visible.Folder));
            var op=visible.Scope;
            var item=Item;
            var moving=files.Count(file=>Carries(kind,file.Operation) && (kind==K.Upload ? file.Done>0 : file.Total!=null));
            return WithAttempt(fact with { ReadSide=visible.ReadSide, ReadPath=visible.ReadPath, WritePath=visible.WritePath,
                Reason=item is {Path:not null,Reason:{} reason} && item.Kind==kind ? Text.Get(reason) : fact.Reason,
                RepairFolder=visible.Folder, BytesDone=op==null ? fact.BytesDone : op.Bytes,
                ItemCount=kind==K.Apply ? null : moving>(fact.ItemCount??0) ? moving : fact.ItemCount,
                PlannedChanges=visible.Total,
                ProcessedChanges=visible.Count });
        }
    }

    private PairActivityInfo WithAttempt(PairActivityInfo shown) => attempt==null ? shown : shown with { RepairLocalRows=attempt.RepairLocalRows,
        RepairRemoteRows=attempt.RepairRemoteRows, RepairLocalComplete=attempt.RepairLocalComplete, RepairRemoteComplete=attempt.RepairRemoteComplete,
        RepairStartedAtUtc=attempt.RepairStartedAtUtc, RepairFirstSync=attempt.RepairFirstSync };
}
