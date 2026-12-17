using K = SyncShark.Core.Contracts.PairActivityKind;

namespace SyncShark.Core.Contracts;

public sealed partial class PairActivitySlot
{
    private readonly record struct Boundary(OperationScope? Scope,K? Kind,Side? ReadSide,Side? WriteSide,string? ReadPath,string? WritePath,
        string? Folder,int? Page,long? Count,DateTimeOffset? Due,string? Reason);

    private Boundary Select(out PairActivityInfo? fact) {
        OperationScope? scope=null;
        K? scan=null;
        if(Wait is {Kind:K.WaitForDropbox}) fact=Wait;
        else if(Visible is {} op) { scope=op; fact=op.Fact; }
        else if(Phase is {Kind:K.Compare or K.Apply}) fact=Phase;
        else if(Wait is {Kind:K.WaitForRetry} && Phase?.Kind==K.WaitForObservations) fact=Wait;
        else if(localReads>0 || remoteReads>0) { scan=localReads<=0 ? K.CheckRemote : remoteReads<=0 ? K.ReadLocal : K.ReadBoth; fact=null; }
        else fact=Wait ?? Phase;
        var kind=scan ?? fact?.Kind;
        if(kind==null) return default;
        var read=scan switch { K.CheckRemote=>Side.Remote,K.ReadLocal=>Side.Local,_=>fact?.ReadSide };
        if(kind==K.WaitForDropbox && localReads>0) read=Side.Local;
        var path=fact?.ReadPath; var write=fact?.WritePath;
        var (itemKind,itemPath)=ItemPath!=null ? (ItemKind,ItemPath) : (shownKind,shownPath);
        if(itemPath!=null && (kind==itemKind || kind==K.ReadBoth && itemKind is K.CheckRemote or K.ReadLocal))
            if(itemKind==K.Record) write=itemPath; else path=itemPath;
        long? count=scan==null ? (scope==null ? fact : Phase)?.ProcessedChanges
            : localReads>0 ? RepairFolder==null ? JournalItems : RepairItems : null;
        return new(scope,kind,read,fact?.WriteSide,path,write,RepairFolder ?? fact?.RepairFolder,
            scan!=null && remoteReads>0 ? ListingOrdinal : fact?.DropboxPage,count,
            fact?.RetryAtUtc,fact?.WaitReason);
    }

    internal PairActivityInfo? Read() {
        lock(this) {
            var visible=Select(out var fact);
            if(visible.Kind is not {} kind) return null;
            if(fact==null) return new(kind,visible.ReadSide,ReadPath:visible.ReadPath,DropboxPage:visible.Page,
                ItemCount:visible.Count,RepairFolder:visible.Folder);
            var op=visible.Scope;
            return fact with { ReadSide=visible.ReadSide, ReadPath=visible.ReadPath, WritePath=visible.WritePath,
                RepairFolder=visible.Folder, BytesDone=op==null ? fact.BytesDone : op.Bytes,
                PlannedChanges=op==null ? fact.PlannedChanges : Phase?.PlannedChanges,
                ProcessedChanges=visible.Count };
        }
    }
}
