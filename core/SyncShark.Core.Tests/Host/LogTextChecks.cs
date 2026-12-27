extern alias cli;
using cli::SyncShark.Cli.Shared;
using cli::SyncShark.Cli.Shared.Api;
using System.Text.Json;
using SyncShark.Core.Act;

namespace SyncShark.Core.Tests.Host;

internal static class LogTextChecks
{
    public static Task Run()
    {
        var row = new ItemRow("old", "Old", "Old", "old", null, null, null, 0, null);
        var recorded = new Recorded(row, RecordKind.Synced, null, null, "new", null, 0);
        var line = Actor.EffectLine(Op.MoveRemote, Side.Remote, recorded);
        Check.Require(RunEvent.TryParseStored(DateTimeOffset.UnixEpoch.ToString(LogLine.TimestampFormat) + LogLine.FieldSeparator + line, out var at, out var parsed), "host rejected move");
        var move = JsonSerializer.Deserialize<LogLineInfo>(JsonSerializer.Serialize(new LogLineInfo(at, parsed), ApiWire.Json), ApiWire.Json)!.Event;
        Check.Require(move.Path == "new" && move.Detail == "old", "remote move lost side spelling");
        var rename = RunEvent.Parse(Actor.EffectLine(Op.RenameCaseLocal, Side.Local, recorded with { NewPath = "OLD" }));
        Check.Require(rename.Path == "OLD" && rename.Detail == "Old", "case rename lost side spelling");
        foreach (var side in new[] { Side.Local, Side.Remote }) {
            var deleted = recorded with { Read = row with { Local = new(true, 1, 0, 0), Remote = new(true, "id", null, null, 0, 0) }, NewPath = null };
            var effect = Actor.EffectLine(side == Side.Local ? Op.DeleteLocal : Op.DeleteRemote, side, deleted);
            Check.Require(effect.EndsWith("\tFolder", StringComparison.Ordinal), "Deletion lost the removed folder kind on " + side);
            var observed = JsonSerializer.SerializeToElement(RunEvent.Parse(effect), ApiWire.Json);
            Check.Require(observed.GetProperty("isFolder").GetBoolean() && !observed.TryGetProperty("size", out _), "Folder kind lost on the wire");
        }
        var error = new IOException("a\tb\r\nc\\d", new System.ComponentModel.Win32Exception(LocalErrors.ErrorAccessDenied, "inner\nmessage"));
        var failure = RunEvent.Parse(LogLine.Of("Failed", "Download", "file", "DownloadIncomplete", "Failed", error));
        Check.Require(failure.Detail == "DownloadIncomplete; IOException: a\tb\r\nc\\d; Win32Exception: inner\nmessage" &&
            RunEvent.Parse("Failed\tRecord\tfile\tFailLocalUnreadable\tFailed") is { What: "Record", Detail: "FailLocalUnreadable" },
            "Error details failed to round trip or a previous failure stopped parsing");
        var card = LogText.Format(move, DateTimeOffset.UnixEpoch);
        Check.Require(card.Contains(Text.Get(TextKey.HumanCardFrom, (TextArg.Path, "old"))) &&
            card.Contains(Text.Get(TextKey.HumanCardTo, (TextArg.Path, "new"))), "move lost its endpoints");
        Check.Require(!LogText.Format(move with { Outcome = "Pending" }).Contains(Text.Get(TextKey.HumanOkLabel)), "uncommitted move rendered as success");
        var sent = RunEvent.Parse(LogLine.Effect(nameof(Op.Upload), "file", "", nameof(Side.Remote), null));
        var direction = Text.Get(TextKey.HumanDirectionUpload);
        Check.Require(LogText.Format(sent).Contains(direction) && !LogText.Format(sent with { Detail = LogLine.CopiedInDropbox }).Contains(direction), "A copy inside Dropbox is shown as sent from this device");
        foreach (var path in new[] { "", "folder" })
        foreach (var local in new[] { 0, 1 })
        foreach (var remote in new[] { 0, 1 })
        {
            var stage = new RunEvent(RunEventKind.Stage, nameof(TextKey.StageRepair), path, $"local={local}; remote={remote}", LogLine.EndedOutcome);
            var text = LogText.Format(stage);
            var complete = local == 1 && remote == 1;
            Check.Require(text.Contains("Complete") == complete && text.Contains("Interrupted") == !complete, "Repair heading disagrees with observed sides");
        }
        var cancelled = new RunEvent(RunEventKind.Stage, nameof(TextKey.StageRepair), "", LogLine.Stopped, LogLine.EndedOutcome);
        var run = RunEvent.Parse(new RunHistory(RunHistory.Repair, LogLine.Requested, DateTimeOffset.UnixEpoch, LogLine.Stopped).Line());
        foreach (var text in new[] { LogText.Format(cancelled), LogText.Format(run) })
            Check.Require(text.Contains("Cancelled") && !text.Contains("Interrupted"), "A cancelled Repair is shown as: " + text);
        foreach (var kind in Enum.GetValues<RunEventKind>())
        {
            var item = RunEvent.Parse(LogLine.Of(kind.ToString(), "test", "a\tb", "detail\nnext", ""));
            Check.Require(item.Path == "a\tb" && item.Detail == "detail\nnext" && LogText.Format(item).Length > 0, "escaped event round trip");
        }
        Check.Require(LogText.Format(new(RunEventKind.Issue, "FailFile", "a\nb", "", "")).Contains(@"a\nb"), "unsafe display character");
        // The label follows the list of notice keys, never the first letters of a word.
        foreach (var (what, label) in new[] { (nameof(TextKey.InfoFolderKept), TextKey.HumanNotice), (nameof(TextKey.FailLocalInUse), TextKey.HumanAttentionFileNotSynced),
            ("InfoUnknown", TextKey.HumanAttention), (nameof(TextKey.FailureCode), TextKey.HumanAttention) })
            Check.Require(LogText.Format(new(RunEventKind.Issue, what, "a", "", "")).Split(Environment.NewLine)[0].EndsWith("  " + Text.Get(label), StringComparison.Ordinal),
                "A line of the log has the wrong label: " + what);
        return Task.CompletedTask;
    }
}
