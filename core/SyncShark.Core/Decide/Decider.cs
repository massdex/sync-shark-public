using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

public sealed record DecideInput(ItemRow Row, FirstRunPolicy Policy, bool FirstSync, DateTimeOffset Now, string? LocalHash, bool IsDeletedName, DeletionRecord? Deletion, (TimeSpan Offset, TimeSpan Uncertainty)? Clock, string CaseRenameSuffix);

public static class Decider
{
    public static Step For(DecideInput input) => throw new NotImplementedException();
    public static (Step? Move, string? Note) ForMove(ItemRow from, ItemRow to, Side movedOn, bool movedTwice) => throw new NotImplementedException();
}
