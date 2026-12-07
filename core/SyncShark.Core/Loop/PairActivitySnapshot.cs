namespace SyncShark.Core.Loop;

internal static class PairActivitySnapshot
{
    internal static PairActivityInfo? Read(PairActivitySlot slot) {
        lock (slot) {
            var scan = (slot.LocalReadToken > 0, slot.RemoteReadToken > 0) switch {
                (true,true) => PairActivityKind.ReadBoth, (true,false) => PairActivityKind.ReadLocal,
                (false,true) => PairActivityKind.CheckRemote, _ => (PairActivityKind?)null };
            if (slot.Wait is { Kind: PairActivityKind.WaitForDropbox } wait)
                return slot.LocalReadToken > 0 ? wait with { ReadSide = Side.Local } : wait;
            if (slot.Operation is {} op) return slot.BytesDone is {} bytes ? op with { BytesDone = bytes } : op;
            if (slot.Phase is { Kind: PairActivityKind.Compare or PairActivityKind.Apply or PairActivityKind.Record }) return slot.Phase;
            if(slot.Wait is {Kind:PairActivityKind.WaitForRetry} && slot.Phase?.Kind==PairActivityKind.WaitForObservations) return slot.Wait;
            if (scan is {} kind) return new(kind, kind == PairActivityKind.ReadBoth ? null : kind == PairActivityKind.ReadLocal ? Side.Local : Side.Remote);
            return slot.Wait ?? slot.Phase;
        }
    }
}
