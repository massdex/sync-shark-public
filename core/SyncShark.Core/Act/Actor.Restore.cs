using SyncShark.Core.Store;
using static SyncShark.Core.Contracts.PairActivitySlot;

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    private async Task<Recorded?> Restore(Step s, string path, RemoteFacts remote, bool ownedRoot, Func<Task<bool>> replacing, CancellationToken ct, CancellationToken spaceExhausted)
    {
        if (await observed.RecoveryAsync(remote.Id, remote.Hash!, string.Empty, ct) is not {} copy) return null;
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(ct, spaceExhausted);
        try { return await reader.WithTransferAsync(TryCopies, admission.Token); }
        catch (OperationCanceledException) when (spaceExhausted.IsCancellationRequested && !ct.IsCancellationRequested) { return null; }

        async Task<Recorded?> TryCopies()
        {
            if (Excluded(s)) return Status(s, RecordKind.Refused); // Left out while it waited.
            while (!spaceExhausted.IsCancellationRequested)
            {
                using var restoring = Show(new(PairActivityKind.Move, WriteSide:Side.Local, WritePath:path, FileSize:remote.Size) { Reason = Text.Get(TextKey.ReasonRestore) });
                if (await files.TryRestore(pair, path, remote, s.Row.Local, copy, reader.NewHash, replacing, ct) is {} restored)
                    return Naming(restored.Kept, Settle(s, ownedRoot, path, restored.Facts, remote)) with { Recovery = copy };
                if (await observed.RecoveryAsync(remote.Id, remote.Hash!, copy.Entry, ct) is not {} next) break;
                copy = next;
            }
            return null;
        }
    }

    /// <summary>Moves the bin entry's version into the place of the synced file, which goes to the bin; the notice ends. False, with nothing changed, when the entry is not usable.</summary>
    internal static async Task<bool> UseKeptAsync(PairDef pair, ItemRow row, string entry, ILocalFiles files, IBaseStore store, CancellationToken ct)
    {
        var path = On(row, Side.Local);
        Task Save(RecordKind kind, string? note = null) => store.RecordAsync(pair.Id, [new(row, kind, row.Local, row.Remote, null, note, 0)], CancellationToken.None);
        try { if (await files.TryRestore(pair, path, null, row.Local, (entry, PathNames.Name(path)), null, Replacing, ct) == null) return false; }
        catch when (files.Read(pair, path) == row.Local) { await Save(RecordKind.Synced, row.LastError); throw; } // The file never left.
        await Save(RecordKind.Synced); // The version just replaced stays the agreed one, so the version now in place is an edit.
        return true;

        // Without the record, a stop before the version is in place reads as a file to download again, not as a deletion on this device.
        async Task<bool> Replacing() { await Save(RecordKind.Unbase); return true; }
    }
}
