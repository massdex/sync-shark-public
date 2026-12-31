namespace SyncShark.Core.LocalFeed;

// One pair attached to the reader of its volume.
internal sealed record VolumeMember(PairDef Pair, Func<PathScope> Scope, JournalPosition Start, Action Changed, Action<string,int?> Repair, Func<bool>? StillLinked, Action<string,long,bool>? Reconcile)
{
    internal readonly PairActivitySlot? Activity = PairActivitySlot.Current.Value;
    internal JournalPosition Cursor = Start;
    internal volatile bool DiskFull;
    // One waiter per position asked while the reader is behind it; each is released when the reader passes it, fails or stops.
    internal readonly Dictionary<JournalPosition,TaskCompletionSource> Waits=[];
    // A subscription is one live reader, not a value: Cursor and Waits change while the loop compares members.
    public bool Equals(VolumeMember? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}
