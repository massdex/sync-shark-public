namespace SyncShark.Dropbox;

// A stream that was not selected can claim the slot on its next successful write.
internal sealed class UploadActivity : IDisposable
{
    private readonly PairActivitySlot slot;
    private PairActivityInfo info;
    private UploadActivity(PairActivitySlot slot,PairActivityInfo info) { this.slot=slot; this.info=info; Update(info.BytesDone); }
    internal static UploadActivity? Start(UploadItem item,int index,int count) => PairActivitySlot.Current.Value is {} slot
        ? new(slot,new(PairActivityKind.Upload,Side.Local,Side.Remote,item.LocalRelativePath,item.RemoteRelativePath,
            count,index,item.Source.Size>0?0:null,item.Source.Size>0?item.Source.Size:null)) : null;
    internal static UploadActivity? Commit(string? path,int count) => PairActivitySlot.Current.Value is {} slot
        ? new(slot,new(PairActivityKind.FinishUpload,WriteSide:Side.Remote,WritePath:path,ItemCount:count)) : null;
    internal void Update(long? bytes,bool finish=false) {
        lock(slot) {
            if(slot.Operation!=null && slot.Operation.Kind!=PairActivityKind.Record && !ReferenceEquals(slot.Operation,info)) return;
            if(finish) info=new(PairActivityKind.FinishUpload,WriteSide:Side.Remote,WritePath:info.WritePath);
            slot.Operation=info; slot.BytesDone=info.BytesTotal!=null?bytes:null;
        }
    }
    public void Dispose() { lock(slot) if(ReferenceEquals(slot.Operation,info)) { slot.Operation=null; slot.BytesDone=null; } }
}
