namespace SyncShark.Core.Act;

// The record reference is the claim: an old completion cannot clear another operation.
internal sealed class ActorActivity(PairActivitySlot slot, PairActivityInfo fact) : IDisposable
{
    internal static ActorActivity? Show(PairActivityInfo fact) {
        if(PairActivitySlot.Current.Value is not {} slot) return null;
        lock(slot) {
            if(slot.Operation is { Kind: not PairActivityKind.Record }) return null;
            slot.Operation=fact; slot.BytesDone=null; return new(slot,fact);
        }
    }
    public void Dispose() { lock(slot) if(ReferenceEquals(slot.Operation,fact)) slot.Operation=null; }
}
