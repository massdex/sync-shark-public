namespace SyncShark.Core.Contracts;

/// <summary>Holds one pair's bounded live activity facts; callers synchronize access on the slot.</summary>
public sealed partial class PairActivitySlot(Action? statusChanged = null)
{
    /// <summary>The slot associated with the current asynchronous flow, if any.</summary>
    public static AsyncLocal<PairActivitySlot?> Current { get; } = new();

    private PairActivityInfo? phase, wait;
    private long remoteReads;
    internal string? ItemPath { get; private set; }
    internal PairActivityKind ItemKind { get; private set; }

    // One borrowed path: background scans must not displace the foreground item. Waking watchers per file costs a host generation each,
    // so only the first visible item after a boundary wake publishes; later items update the snapshot until the next boundary (page, batch, operation).
    // The woken path is kept as a copy because watchers read after the borrowed lease may already have cleared it.
    private bool announce;
    private string? shownPath;
    private PairActivityKind shownKind;
    internal ItemLease At(PairActivityKind kind,string path) {
        lock(this) {
            if(ItemPath!=null && kind is PairActivityKind.ReadLocal or PairActivityKind.CheckRemote && ItemKind is PairActivityKind.Compare or PairActivityKind.Record) return default;
            var before=announce ? Select(out _) : default; ItemKind=kind; ItemPath=path;
            if(announce && before!=Select(out _)) { announce=false; shownKind=kind; shownPath=path; statusChanged?.Invoke(); }
            return new(this,kind,path);
        }
    }
    internal readonly struct ItemLease(PairActivitySlot slot,PairActivityKind kind,string path) : IDisposable {
        public void Dispose() {
            if(slot!=null) lock(slot) if(slot.ItemKind==kind && ReferenceEquals(slot.ItemPath,path)) slot.ItemPath=null;
        }
    }
    /// <summary>The current engine phase, also tracked while a foreground operation is visible.</summary>
    public PairActivityInfo? Phase { get => phase; set => SetFact(ref phase,value); }
    /// <summary>The current wait, retained while higher-priority activity is visible.</summary>
    public PairActivityInfo? Wait { get => wait; set => SetFact(ref wait,value); }
    internal void SetPhase(PairActivityKind kind, int? count=null, DateTimeOffset? due=null, Side? read=null, string? reason=null,string? path=null) {
        Phase=new(kind,read,ReadPath:path,ItemCount:count,RetryAtUtc:due,WaitReason:reason);
    }
    private int journalItems;
    /// <summary>Item count reported for the local journal read.</summary>
    public int JournalItems { get=>journalItems; set=>SetFact(ref journalItems,value); }
    private long repairItems;
    /// <summary>Item count reported for the local Repair walk.</summary>
    public long RepairItems { get=>repairItems; set=>SetFact(ref repairItems,value); }
    private int listingOrdinal;
    /// <summary>One-based page number during an active remote listing.</summary>
    public int ListingOrdinal { get=>listingOrdinal; set=>SetFact(ref listingOrdinal,value); }
    private string? repairFolder;
    /// <summary>The folder currently being repaired, or null outside that repair.</summary>
    public string? RepairFolder { get=>repairFolder; set=>SetFact(ref repairFolder,value); }
    private long localReads;
    /// <summary>Number of active local readers; update compound counts under the slot lock.</summary>
    public long LocalReadToken { get=>localReads; set=>SetFact(ref localReads,value); }
    /// <summary>Number of active remote readers; the first starts a new listing at page one.</summary>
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
    private void Publish(Boundary before) { if(statusChanged!=null && before!=Select(out _)) { shownPath=null; announce=true; statusChanged(); } }

    // The card scope ends before a batch reports its results. File membership never wakes status watchers.
    private static long ordinal;
    private readonly Dictionary<long,WorkingFile> files = [];
    /// <summary>Snapshot of executing files, including those awaiting their batch result.</summary>
    public WorkingFile[] Files { get { lock(this) return [..files.Values]; } }
    /// <summary>A file starts at execution, not when its caller queues it, and stays through reporting.</summary>
    public sealed class WorkingFile(PairActivitySlot slot) : IDisposable
    {
        private long done;
        /// <summary>Process-wide start order, independent of log positions.</summary>
        public long Ordinal { get; private set; }
        /// <summary>The planned file effect now executing.</summary>
        public Op Operation { get; private set; }
        /// <summary>Pair-relative destination.</summary>
        public string Path { get; private set; } = string.Empty;
        /// <summary>Pair-relative source for a move.</summary>
        public string Previous { get; private set; } = string.Empty;
        /// <summary>Validated transfer length, when available.</summary>
        public long? Total { get; private set; }
        /// <summary>Latest absolute byte position.</summary>
        public long Done => Interlocked.Read(ref done);
        /// <summary>Register at actual execution, after admission.</summary>
        public void Start(Op operation,string path,string previous = "",long? total = null) {
            Operation=operation; Path=path; Previous=previous; Total=total;
            lock(slot) { Ordinal=Interlocked.Increment(ref ordinal); slot.files.Add(Ordinal,this); }
        }
        /// <summary>Sample the last completed write without publishing status.</summary>
        public void Update(long position) => Interlocked.Exchange(ref done,position);
        /// <summary>Remove the file after reporting or abandoning the effect.</summary>
        public void Dispose() { if(Ordinal!=0) lock(slot) slot.files.Remove(Ordinal); }
    }
    internal static WorkingFile? StartFile() => Current.Value is {} slot ? new(slot) : null;

    private readonly LinkedList<OperationScope> active = new(), recording = new();
    private OperationScope? Visible => (active.First ?? recording.First)?.Value;
    /// <summary>The visible operation, preferring active file work over result recording.</summary>
    public PairActivityInfo? Operation => Visible?.Fact;
    /// <summary>Progress reported by the visible operation, if known.</summary>
    public long? BytesDone => Visible?.Bytes;

    /// <summary>Track only executing scopes so completion immediately reveals another live item.</summary>
    public static OperationScope? Show(PairActivityInfo fact) => Current.Value is {} slot ? slot.Enter(fact) : null;

    /// <summary>Tracks an operation until its returned scope is disposed.</summary>
    public OperationScope Enter(PairActivityInfo fact)
    {
        lock (this) { var before=Select(out _); var scope=new OperationScope(this,fact); Publish(before); return scope; }
    }

    /// <summary>Tracks progress for one operation and removes it from the slot on disposal.</summary>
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

        /// <summary>Reports progress when a total is known and optionally marks upload finalization.</summary>
        public void Update(long bytes, bool finish)
        {
            lock (slot) {
                Bytes = Fact.BytesTotal == null ? null : bytes;
                if(finish && Fact.Kind!=PairActivityKind.FinishUpload) {
                    var before=slot.Select(out _); Fact=Fact with {Kind=PairActivityKind.FinishUpload}; slot.Publish(before);
                }
            }
        }

        /// <summary>Removes this operation, exposing any remaining work.</summary>
        public void Dispose() { lock(slot) if(node.List is {} list) { var before=slot.Select(out _); list.Remove(node); slot.Publish(before); } }
    }
    /// <summary>Number of active rate-limit waits tracked by the provider.</summary>
    public long WaitToken { get; set; }
}
