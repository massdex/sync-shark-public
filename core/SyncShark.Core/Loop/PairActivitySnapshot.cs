namespace SyncShark.Core.Loop;

internal static class PairActivitySnapshot
{
    internal static PairActivityInfo? Read(PairActivitySlot slot) {
        lock (slot) {
            var fact=Sample(slot);
            return fact!=null && slot.RepairFolder!=null ? fact with {RepairFolder=slot.RepairFolder} : fact;
        }
    }

    private static PairActivityInfo? Sample(PairActivitySlot slot) {
        var scan = (slot.LocalReadToken > 0, slot.RemoteReadToken > 0) switch {
            (true,true) => PairActivityKind.ReadBoth, (true,false) => PairActivityKind.ReadLocal,
            (false,true) => PairActivityKind.CheckRemote, _ => (PairActivityKind?)null };
        if (slot.Wait is { Kind: PairActivityKind.WaitForDropbox } wait)
            return slot.LocalReadToken > 0 ? wait with { ReadSide = Side.Local } : wait;
        if (slot.Operation is {} op) return op with { BytesDone=slot.BytesDone, PlannedChanges=slot.Phase?.PlannedChanges, ProcessedChanges=slot.Phase?.ProcessedChanges };
        if (slot.Phase is { Kind: PairActivityKind.Compare or PairActivityKind.Apply }) return slot.Phase;
        if(slot.Wait is {Kind:PairActivityKind.WaitForRetry} && slot.Phase?.Kind==PairActivityKind.WaitForObservations) return slot.Wait;
        if (scan is {} kind) return new(kind, kind == PairActivityKind.ReadBoth ? null : kind == PairActivityKind.ReadLocal ? Side.Local : Side.Remote,
            ItemCount:slot.LocalReadToken>0?slot.LocalItems:null, DropboxPage:slot.RemoteReadToken>0?slot.ListingOrdinal:null);
        return slot.Wait ?? slot.Phase;
    }
}
