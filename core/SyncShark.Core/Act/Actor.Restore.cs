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
            while (!spaceExhausted.IsCancellationRequested)
            {
                using var restoring = Show(new(PairActivityKind.Move, Side.Local, Side.Local, copy.Path, path, FileSize:remote.Size));
                if (await files.TryRestore(pair, path, remote, s.Row.Local, copy, reader.NewHash, replacing, ct) is {} restored)
                    return Settle(s, ownedRoot, path, restored, remote) with { Recovery = copy };
                if (await observed.RecoveryAsync(remote.Id, remote.Hash!, copy.Entry, ct) is not {} next) break;
                copy = next;
            }
            return null;
        }
    }
}
