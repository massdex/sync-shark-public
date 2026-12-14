using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

/// <summary>Mirrors a matched move only while the other side holds the original and its destination is free.</summary>
public sealed class MoveRule
{
    internal static (Step? Move, string? Note) For(ItemRow from, ItemRow to, Side movedOn, bool movedTwice)
    {
        if (movedTwice) return (null, $"{nameof(TextKey.InfoMovedTwice)}\t{from.Path}");
        if (from.Base is not { } saved) return (null, null);
        var localMove = movedOn == Side.Local;
        if (localMove ? from.Remote is null : from.Local is null) return (null, $"{nameof(TextKey.InfoMoveDeleted)}	{from.Path}");
        if (localMove ? saved.RemoteId is not null && from.Remote!.Id != saved.RemoteId
            : saved.LocalFileId is not null && from.Local!.FileId != saved.LocalFileId) return (null, null);
        var changed = localMove
            ? Decider.RemoteChanged(from.Remote!, saved)
            : Decider.LocalChanged(from.Local!, saved, null) != false;
        if (changed) return (null, $"{nameof(TextKey.InfoMoveEdited)}\t{from.Path}");
        if (localMove ? to.Remote is not null : to.Local is not null) return (null, null);
        return (new(localMove ? Op.MoveRemote : Op.MoveLocal, from, to.Path, Other: to), null);
    }
}
