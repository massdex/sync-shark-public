extern alias cli;
using cli::SyncShark.Cli.Shared;

namespace SyncShark.Core.Tests.Host;

internal static class LogTextChecks
{
    public static Task Run()
    {
        var move = RunEvent.Parse(LogLine.Of(nameof(RunEventKind.Effect), nameof(Op.MoveRemote), "new", "old", nameof(Side.Remote)));
        var card = LogText.Format(move, DateTimeOffset.UnixEpoch);
        Check.Require(card.Contains(Text.Get(TextKey.HumanCardFrom, (TextArg.Path, "old"))) &&
            card.Contains(Text.Get(TextKey.HumanCardTo, (TextArg.Path, "new"))), "move lost its endpoints");
        Check.Require(!LogText.Format(move with { Outcome = "Pending" }).Contains(Text.Get(TextKey.HumanOkLabel)), "uncommitted move rendered as success");
        foreach (var kind in Enum.GetValues<RunEventKind>())
        {
            var item = RunEvent.Parse(LogLine.Of(kind.ToString(), "test", "a\tb", "detail\nnext", ""));
            Check.Require(item.Path == "a\tb" && item.Detail == "detail\nnext" && LogText.Format(item).Length > 0, "escaped event round trip");
        }
        Check.Require(LogText.Format(new(RunEventKind.Issue, "FailFile", "a\nb", "", "")).Contains(@"a\nb"), "unsafe display character");
        return Task.CompletedTask;
    }
}
