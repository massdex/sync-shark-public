using SyncShark.Cases.Tests.Decide;
using SyncShark.Core.Decide;

namespace SyncShark.Core.Tests.Decide;

/// <summary>Holds the engine to the shared decision table and Windows residency rules.</summary>
internal static class DecideChecks
{
    internal static DateTimeOffset Stamp => DecideCases.Stamp;
    internal static ItemRow Synced => DecideCases.Synced;

    public static Task Run() => Check.All([
        .. DecideCases.Decisions.Select(c => Same(c.Id, c.Expected, () => Decider.For(c.Input))),
        .. DecideCases.Moves().Select(c => Same(c.Id, (c.Move, c.Note), () => Decider.ForMove(c.From, c.To, c.MovedOn, c.MovedTwice))),
        .. DecideCases.Times().Select(c => Same(c.Id, c.Expected, c.Answer))]);

    internal static Task NeutralResidency()
    {
        var full = Synced;
        var cold = full with { Local = full.Local! with { Cloud = FileAttributes.Offline } };
        var input = new DecideInput(cold, null, Stamp, null, false, null, null, SettingsParser.Load().CaseRenameSuffix, WantOnline: null);
        Check.Require(Decider.For(input).Op == Op.Record && Decider.For(input with { Row = full }).Op == Op.Record, "Inner pair changed residency");
        var touched = input with { Row = cold with { Local = cold.Local! with { MtimeTicks = 0 } } };
        Check.Require(Decider.For(touched).Op == Op.NeedHash && Decider.For(touched with { LocalHash = cold.Remote!.Hash }).Op == Op.Record, "Matching label triggered a download");
        var arrival = cold with { Local = null, Base = null };
        Check.Require(Decider.For(input with { Row = arrival }).Op == Op.Download, "Inner pair placed an online-only file");
        var changed = cold with { Remote = cold.Remote! with { Hash = "changed", Rev = "next" } };
        Check.Require(Decider.For(input with { Row = changed }).Op == Op.Download, "Inner pair did not take the changed version in full");
        var removed = cold with { Remote = null };
        Check.Require(Decider.For(input with { Row = removed, LocalHash = cold.Remote!.Hash }).Op == Op.DeleteLocal, "Inner pair ignored the deletion");
        var moved = arrival with { Path = "new", Key = "NEW", RemoteName = "new" };
        Check.Require(Decider.ForMove(removed, moved, Side.Remote, false).Move == new Step(Op.MoveLocal, removed, moved.Path, Other: moved), "Inner pair ignored the move");
        return Task.CompletedTask;
    }

    private static Check Same<T>(string id, T expected, Func<T> decide) => new(id, () =>
    {
        var actual = decide();
        Check.Require(Equals(expected, actual), $"Expected {expected}, got {actual}");
        return Task.CompletedTask;
    });
}
