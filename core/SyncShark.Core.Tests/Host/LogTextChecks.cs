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
        foreach (var path in new[] { "", "folder" })
        foreach (var local in new[] { 0, 1 })
        foreach (var remote in new[] { 0, 1 })
        {
            var stage = new RunEvent(RunEventKind.Stage, nameof(TextKey.StageRepair), path, $"local={local}; remote={remote}", LogLine.EndedOutcome);
            var text = LogText.Format(stage);
            var complete = local == 1 && remote == 1;
            Check.Require(text.Contains("Complete") == complete && text.Contains("Interrupted") == !complete, "Repair heading disagrees with observed sides");
        }
        foreach (var kind in Enum.GetValues<RunEventKind>())
        {
            var item = RunEvent.Parse(LogLine.Of(kind.ToString(), "test", "a\tb", "detail\nnext", ""));
            Check.Require(item.Path == "a\tb" && item.Detail == "detail\nnext" && LogText.Format(item).Length > 0, "escaped event round trip");
        }
        Check.Require(LogText.Format(new(RunEventKind.Issue, "FailFile", "a\nb", "", "")).Contains(@"a\nb"), "unsafe display character");
        return Task.CompletedTask;
    }
}
