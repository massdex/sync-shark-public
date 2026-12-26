using SyncShark.Core.Decide;

namespace SyncShark.Core.Tests.Decide;

internal static class MoveRuleChecks
{
    public static Task Run()
    {
        var original = DecideChecks.Synced;
        foreach (var movedOn in new[] { Side.Local, Side.Remote })
        {
            var local = movedOn == Side.Local;
            var source = original with { Local = local ? null : original.Local, Remote = local ? original.Remote : null };
            var to = original with { Key = "NEW", Path = "new", Local = local ? original.Local : null, Remote = local ? null : original.Remote, Base = null };
            var result = Decider.ForMove(source, to, movedOn, false);
            Check.Require(result == (new Step(local ? Op.MoveRemote : Op.MoveLocal, source, to.Path, Other: to), (string?)null), "mirror the matched move");
            var occupied = to with { Local = original.Local, Remote = original.Remote };
            Check.Require(Decider.ForMove(source, occupied, movedOn, false) == (null, (string?)null), "occupied destination splits");
            var changed = local ? source with { Remote = original.Remote! with { Hash = "different" } } : source with { Local = original.Local! with { Size = original.Local!.Size + 1 } };
            Check.Require(Decider.ForMove(changed, to, movedOn, false) == (null, $"{nameof(TextKey.InfoMoveEdited)}\t{source.Path}"), "edit splits with destination note");
            var replaced = local ? source with { Remote = original.Remote! with { Id = "other" } } : source with { Local = original.Local! with { FileId = original.Local!.FileId + 1 } };
            Check.Require(Decider.ForMove(replaced, to, movedOn, false) == (null, (string?)null), "a different item on the other side is not moved");
            Check.Require(Decider.ForMove(source with { Base = null }, to, movedOn, false) == (null, (string?)null), "no baseline, no move");
            Check.Require(Decider.ForMove(source, to, movedOn, true) == (null, $"{nameof(TextKey.InfoMovedTwice)}\t{source.Path}"), "dual move always splits");
            Check.Require(Decider.ForMove(source with { Local = null, Remote = null }, to, movedOn, false) == (null, $"{nameof(TextKey.InfoMoveDeleted)}	{source.Path}"), "move/delete keeps the arrival with one notice");
        }
        return Task.CompletedTask;
    }
}
