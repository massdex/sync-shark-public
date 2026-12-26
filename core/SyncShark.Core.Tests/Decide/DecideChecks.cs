using SyncShark.Cases.Tests.Decide;
using SyncShark.Core.Decide;

namespace SyncShark.Core.Tests.Decide;

/// <summary>Holds the engine to every example of the shared decision table.</summary>
internal static class DecideChecks
{
    internal static DateTimeOffset Stamp => DecideCases.Stamp;
    internal static ItemRow Synced => DecideCases.Synced;

    public static Task Run() => Check.All([
        .. DecideCases.Decisions.Select(c => Same(c.Id, c.Expected, () => Decider.For(c.Input))),
        .. DecideCases.Moves().Select(c => Same(c.Id, (c.Move, c.Note), () => Decider.ForMove(c.From, c.To, c.MovedOn, c.MovedTwice))),
        .. DecideCases.Times().Select(c => Same(c.Id, c.Expected, c.Answer))]);

    private static Check Same<T>(string id, T expected, Func<T> decide) => new(id, () =>
    {
        var actual = decide();
        Check.Require(Equals(expected, actual), $"Expected {expected}, got {actual}");
        return Task.CompletedTask;
    });
}
