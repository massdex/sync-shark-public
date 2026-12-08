using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

/// <summary>Determines whether deletion history proves a local-only item should be recycled.</summary>
public sealed class FirstSync
{
    internal static Step LocalOnly(DecideInput input, LocalFacts local)
    {
        var row = input.Row;
        if (!input.FirstSync || !input.IsDeletedName) return Decider.FromLocal(row);
        if (local.IsFolder) return row.LastError?.Split('\t', 2)[0] == nameof(TextKey.InfoFolderKept) ? Decider.FromLocal(row) : new(Op.DeleteLocal, row);
        var modified = new DateTimeOffset(local.MtimeTicks, TimeSpan.Zero);
        if (!TimeRules.Unreliable(modified, input.Now) && input.Clock is not null)
        {
            if (input.Deletion is null) return new(Op.NeedDeletion, row);
            if (input.Deletion is { IsDeleted: true, DeletedAt: { } deleted, LastHash: { } hash } &&
                TimeRules.DefinitelyDeletedLater(modified, deleted, input.Clock))
            {
                if (input.LocalHash is null) return new(Op.NeedHash, row);
                if (input.LocalHash == hash) return new(Op.DeleteLocal, row);
            }
        }
        return Decider.FromLocal(row);
    }
}
