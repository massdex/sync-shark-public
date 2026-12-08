namespace SyncShark.Core.Contracts;

/// <summary>Holds one pair's bounded live activity facts; callers synchronize access on the slot.</summary>
public sealed class PairActivitySlot(Action? statusChanged = null)
{
    public static AsyncLocal<PairActivitySlot?> Current { get; } = new();

    private PairActivityInfo? phase, wait;
    private long remoteReads;
    internal string? ItemPath { get; private set; }
    internal PairActivityKind ItemKind { get; private set; }

    // One borrowed path, not an event: background scans must not displace the foreground item.
    internal ItemLease At(PairActivityKind kind,string path) {
        lock(this) {
            if(ItemPath!=null && kind is PairActivityKind.ReadLocal or PairActivityKind.CheckRemote && ItemKind is PairActivityKind.Compare or PairActivityKind.Record) return default;
            ItemKind=kind; ItemPath=path;
            return new(this,kind,path);
        }
    }
    internal readonly struct ItemLease(PairActivitySlot slot,PairActivityKind kind,string path) : IDisposable {
        public void Dispose() {
            if(slot!=null) lock(slot) if(slot.ItemKind==kind && ReferenceEquals(slot.ItemPath,path)) slot.ItemPath=null;
        }
    }
    public PairActivityInfo? Phase { get => phase; set => SetFact(ref phase,value); }
    public PairActivityInfo? Wait { get => wait; set => SetFact(ref wait,value); }
    internal void SetPhase(PairActivityKind kind, int? count=null, DateTimeOffset? due=null, Side? read=null, string? reason=null,string? path=null) {
        lock(this) Phase=new(kind,read,ReadPath:path,ItemCount:count,RetryAtUtc:due,WaitReason:reason);
    }
    public int JournalItems { get; set; }
    public long RepairItems { get; set; }
    public int ListingOrdinal { get; set; }
    public string? RepairFolder { get; set; }
    public long LocalReadToken { get; set; }
    public long RemoteReadToken
    {
        get => remoteReads;
        set {
            bool reading=remoteReads>0; remoteReads=value;
            if (!reading && value>0) ListingOrdinal=1;
            if (phase?.Kind==PairActivityKind.Idle && reading!=(value>0)) statusChanged?.Invoke();
        }
    }

    private void SetFact(ref PairActivityInfo? field,PairActivityInfo? value)
    {
        var previous=field?.Kind; field=value;
        // Compare and Apply alternate for every batch, but both already report working.
        static PairActivityKind? SignalKind(PairActivityKind? kind) => kind == PairActivityKind.Apply ? PairActivityKind.Compare : kind;
        if (SignalKind(previous)!=SignalKind(value?.Kind)) statusChanged?.Invoke();
    }

    private readonly LinkedList<OperationScope> active = new(), recording = new();
    private OperationScope? Visible => (active.First ?? recording.First)?.Value;
    public PairActivityInfo? Operation => Visible?.Fact;
    public long? BytesDone => Visible?.Bytes;

    /// <summary>Track only executing scopes so completion immediately reveals another live item.</summary>
    public static OperationScope? Show(PairActivityInfo fact) => Current.Value is {} slot ? slot.Enter(fact) : null;

    public OperationScope Enter(PairActivityInfo fact)
    {
        lock (this) return new OperationScope(this, fact);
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
                if (finish) Fact = new(PairActivityKind.FinishUpload, WriteSide:Side.Remote, WritePath:Fact.WritePath, ItemCount:Fact.ItemCount, ItemIndex:Fact.ItemIndex);
                Bytes = Fact.BytesTotal == null ? null : bytes;
            }
        }

        public void Dispose() { lock (slot) node.List?.Remove(node); }
    }
    public long WaitToken { get; set; }
}
