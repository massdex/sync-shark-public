namespace SyncShark.Core.Contracts;

/// <summary>Holds one pair's bounded live activity facts; callers synchronize access on the slot.</summary>
public sealed partial class PairActivitySlot(Action? statusChanged = null)
{
    public static AsyncLocal<PairActivitySlot?> Current { get; } = new();

    private PairActivityInfo? phase, wait;
    private long remoteReads;
    internal string? ItemPath { get; private set; }
    internal PairActivityKind ItemKind { get; private set; }

    // One borrowed path: background scans must not displace the foreground item.
    internal ItemLease At(PairActivityKind kind,string path) {
        lock(this) {
            if(ItemPath!=null && kind is PairActivityKind.ReadLocal or PairActivityKind.CheckRemote && ItemKind is PairActivityKind.Compare or PairActivityKind.Record) return default;
            var before=Select(out _); ItemKind=kind; ItemPath=path; Publish(before);
            return new(this,kind,path);
        }
    }
    internal readonly struct ItemLease(PairActivitySlot slot,PairActivityKind kind,string path) : IDisposable {
        public void Dispose() {
            if(slot!=null) lock(slot) if(slot.ItemKind==kind && ReferenceEquals(slot.ItemPath,path)) { var before=slot.Select(out _); slot.ItemPath=null; slot.Publish(before); }
        }
    }
    public PairActivityInfo? Phase { get => phase; set => SetFact(ref phase,value); }
    public PairActivityInfo? Wait { get => wait; set => SetFact(ref wait,value); }
    internal void SetPhase(PairActivityKind kind, int? count=null, DateTimeOffset? due=null, Side? read=null, string? reason=null,string? path=null) {
        Phase=new(kind,read,ReadPath:path,ItemCount:count,RetryAtUtc:due,WaitReason:reason);
    }
    public int JournalItems { get; set; }
    public long RepairItems { get; set; }
    private int listingOrdinal;
    public int ListingOrdinal { get=>listingOrdinal; set=>SetFact(ref listingOrdinal,value); }
    private string? repairFolder;
    public string? RepairFolder { get=>repairFolder; set=>SetFact(ref repairFolder,value); }
    private long localReads;
    public long LocalReadToken { get=>localReads; set=>SetFact(ref localReads,value); }
    public long RemoteReadToken
    {
        get => remoteReads;
        set {
            lock(this) {
                var before=Select(out _);
                if(remoteReads<=0 && value>0) listingOrdinal=1;
                remoteReads=value; Publish(before);
            }
        }
    }

    private void SetFact<T>(ref T field,T value) {
        lock(this) { var before=Select(out _); field=value; Publish(before); }
    }
    private void Publish(Boundary before) { if(statusChanged!=null && before!=Select(out _)) statusChanged(); }

    private readonly LinkedList<OperationScope> active = new(), recording = new();
    private OperationScope? Visible => (active.First ?? recording.First)?.Value;
    public PairActivityInfo? Operation => Visible?.Fact;
    public long? BytesDone => Visible?.Bytes;

    /// <summary>Track only executing scopes so completion immediately reveals another live item.</summary>
    public static OperationScope? Show(PairActivityInfo fact) => Current.Value is {} slot ? slot.Enter(fact) : null;

    public OperationScope Enter(PairActivityInfo fact)
    {
        lock (this) { var before=Select(out _); var scope=new OperationScope(this,fact); Publish(before); return scope; }
    }

    public sealed class OperationScope : IDisposable
    {
        private readonly PairActivitySlot slot;
        private readonly LinkedListNode<OperationScope> node;
        internal PairActivityInfo Fact { get; private set; }
        internal long? Bytes { get; private set; }

        internal OperationScope(PairActivitySlot slot, PairActivityInfo fact)
        {
            this.slot = slot; Fact = fact; Bytes = fact.BytesDone;
            // Recording a result must not hide a transfer that is still in flight.
            node = (fact.Kind == PairActivityKind.Record ? slot.recording : slot.active).AddLast(this);
        }

        public void Update(long bytes, bool finish)
        {
            lock (slot) {
                Bytes = Fact.BytesTotal == null ? null : bytes;
                if(finish && Fact.Kind!=PairActivityKind.FinishUpload) {
                    var before=slot.Select(out _); Fact=Fact with {Kind=PairActivityKind.FinishUpload}; slot.Publish(before);
                }
            }
        }

        public void Dispose() { lock(slot) if(node.List is {} list) { var before=slot.Select(out _); list.Remove(node); slot.Publish(before); } }
    }
    public long WaitToken { get; set; }
}
