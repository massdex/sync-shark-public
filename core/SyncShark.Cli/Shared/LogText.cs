using System.Globalization;
using System.Text;

namespace SyncShark.Cli.Shared;

/// <summary>Renders observed facts without substituting a successful operation for an unknown one.</summary>
public static class LogText
{
    /// <summary>Formats a live event at observation time.</summary>
    public static string Format(RunEvent value) => Format(value, DateTimeOffset.UtcNow);

    /// <summary>Formats a historical event at its recorded time, not the time the reader opened the log.</summary>
    public static string Format(RunEvent value, DateTimeOffset recordedAt)
    {
        if (value.Kind == RunEventKind.Effect) return EffectText(value, recordedAt);
        if (value.Kind == RunEventKind.ProviderRequest && value.Outcome.Length != 0) return string.Empty;
        var clock = DisplayClock(recordedAt);
        switch (value.Kind)
        {
            case RunEventKind.Stage: return StageText(value, clock);
            case RunEventKind.ProviderRequest:
                var active = Text.Get(TextKey.HumanStageActive, (TextArg.Time, clock));
                return value.Detail.Length == 0 ? active : active + Environment.NewLine + Text.Get(TextKey.HumanIndent) + LogLine.EscapeDisplay(value.Detail);
            case RunEventKind.Wait:
                return AttentionText(value, clock, TextKey.HumanWaitLabel, null) + Environment.NewLine + Text.Get(TextKey.HumanWaitActivity);
            case RunEventKind.Failed:
                var stopped = value.What == nameof(OperationCanceledException);
                return AttentionText(value, clock, stopped ? TextKey.HumanStopped : TextKey.HumanError,
                    stopped ? TextKey.HumanAttentionStoppedResult : null);
            default:
                var informational = value.What.StartsWith("Info", StringComparison.Ordinal);
                var failing = value.What.StartsWith("Fail", StringComparison.Ordinal);
                return AttentionText(value, clock, informational ? TextKey.HumanNotice : failing
                    ? TextKey.HumanAttentionFileNotSynced : TextKey.HumanAttention,
                    informational ? TextKey.HumanAttentionAutomaticResult : TextKey.HumanAttentionUnsyncedResult);
        }
    }

    private static string StageText(RunEvent item, string clock)
    {
        var typed = Enum.TryParse<TextKey>(item.What, out var key) && key.ToString() == item.What && Enum.IsDefined(key);
        var name = typed ? Text.Get(key) : LogLine.EscapeDisplay(item.What);
        var ended = item.Outcome == LogLine.EndedOutcome;
        // The run's completion line: the finished banner, then its applied count and elapsed time.
        if (typed && ended && key == TextKey.ResultRunCompleted)
            return Text.Get(TextKey.HumanStageHeading, (TextArg.Time, clock), (TextArg.Name, Text.Get(TextKey.HumanFinished,
                (TextArg.Name, Text.Get(TextKey.HumanTitleRepair)), (TextArg.Status, Text.Get(TextKey.HumanFinishedComplete)), (TextArg.Suffix, string.Empty))))
                + Environment.NewLine + LogLine.EscapeDisplay(item.Detail);
        var heading = Text.Get(TextKey.HumanStageHeading, (TextArg.Time, clock), (TextArg.Name, name));
        var builder = new StringBuilder(heading);
        if (item.Outcome == nameof(RunEventKind.Failed) || (ended && item.RepairStage && !item.SuccessfulRepairEnd))
            builder.AppendLine().Append(Text.Get(TextKey.HumanStageInterrupted, (TextArg.Indent, Text.Get(TextKey.HumanIndent)),
                (TextArg.Name, name), (TextArg.Elapsed, Text.Get(TextKey.HumanNotMeasured))));
        else if (ended)
        {
            builder.AppendLine().Append(Text.Get(TextKey.HumanStageCompleteNoCount, (TextArg.Indent, Text.Get(TextKey.HumanIndent)),
                (TextArg.Name, name), (TextArg.Elapsed, Text.Get(TextKey.HumanNotMeasured))));
        }
        var detail = item.Detail;
        if (detail.Length != 0) builder.AppendLine().Append(LogLine.EscapeDisplay(detail));
        return builder.ToString();
    }

    /// <summary>A live line under the current time, as every block heading shows it.</summary>
    internal static string Heading(string text) =>
        Text.Get(TextKey.HumanStageHeading, (TextArg.Time, DisplayClock(DateTimeOffset.UtcNow)), (TextArg.Name, text));

    private static string DisplayClock(DateTimeOffset at) =>
        at.UtcDateTime.ToString(Text.Get(TextKey.HumanClockFormat), CultureInfo.InvariantCulture);

    private static string EffectText(RunEvent item, DateTimeOffset recordedAt)
    {
        var move = item.What is nameof(Op.MoveLocal) or nameof(Op.MoveRemote) or nameof(Op.RenameCaseLocal) or nameof(Op.RenameCaseRemote);
        var committed = item.Outcome is nameof(Side.Local) or nameof(Side.Remote);
        if (move && committed && (item.Detail.Length == 0 || item.Path.Length == 0)) return string.Empty;
        var clock = DisplayClock(recordedAt);
        var card = committed ? CardText(item.What) : null;
        var heading = card is { } known ? Text.Get(TextKey.HumanCardHeading, (TextArg.Time, clock),
            (TextArg.Label, Text.Get(TextKey.HumanOkLabel)), (TextArg.Operation, Text.Get(known.Operation))) :
            Text.Get(TextKey.HumanStageHeading, (TextArg.Time, clock), (TextArg.Name, LogLine.EscapeDisplay(item.What)));
        var builder = new StringBuilder(heading);
        if (card.HasValue && move)
        {
            AppendLine(builder, TextKey.HumanCardFrom, TextArg.Path, item.Detail);
            AppendLine(builder, TextKey.HumanCardTo, TextArg.Path, item.Path);
        }
        else
        {
            AppendLine(builder, TextKey.HumanCardFile, TextArg.Path, item.Path);
            AppendLine(builder, TextKey.HumanAttentionReason, TextArg.Message, item.Detail);
        }
        if (item.What is nameof(Op.Upload) or nameof(Op.Download))
            AppendLine(builder, TextKey.HumanCardDirection, TextArg.Message, Text.Get(item.What == nameof(Op.Upload) ? TextKey.HumanDirectionUpload : TextKey.HumanDirectionDownload));
        if (committed) AppendLine(builder, TextKey.HumanCardSide, TextArg.Side, Text.Get(item.Outcome == nameof(Side.Local) ? TextKey.HumanSideLocal : TextKey.HumanSideDropbox));
        if (card is { } result) AppendLine(builder, TextKey.HumanCardResult, TextArg.Message, Text.Get(result.Result));
        else AppendLine(builder, TextKey.HumanCardResult, TextArg.Message, item.Outcome);
        return builder.ToString();
    }

    private static string AttentionText(RunEvent value, string clock, TextKey label, TextKey? result)
    {
        var item = value;
        var builder = new StringBuilder(Text.Get(TextKey.HumanAttentionHeading, (TextArg.Time, clock), (TextArg.Label, Text.Get(label))));
        AppendLine(builder, TextKey.HumanCardFile, TextArg.Path, item.Path);
        AppendLine(builder, TextKey.HumanAttentionReason, TextArg.Message, item.Detail.Length == 0 ? item.What : item.Detail);
        if (result is { } key) AppendLine(builder, TextKey.HumanAttentionResult, TextArg.Message, Text.Get(key));
        return builder.ToString();
    }

    private static void AppendLine(StringBuilder builder, TextKey template, TextArg argument, string value)
    {
        if (value.Length != 0) builder.AppendLine().Append(Text.Get(template, (argument, LogLine.EscapeDisplay(value))));
    }

    private static (TextKey Operation, TextKey Result)? CardText(string op) => op switch
    {
        nameof(Op.Upload) => (TextKey.HumanOperationUpload, TextKey.HumanResultSynced),
        nameof(Op.Download) => (TextKey.HumanOperationDownload, TextKey.HumanResultSynced),
        nameof(Op.CreateRemoteFolder) or nameof(Op.CreateLocalFolder) => (TextKey.HumanOperationFolderCreate, TextKey.HumanResultFolderCreated),
        nameof(Op.DeleteRemote) or nameof(Op.DeleteLocal) => (TextKey.HumanOperationRemove, TextKey.HumanResultRemovalCommitted),
        nameof(Op.MoveRemote) or nameof(Op.MoveLocal) or nameof(Op.RenameCaseLocal) or nameof(Op.RenameCaseRemote) => (TextKey.HumanOperationMove, TextKey.HumanResultMoveCommitted),
        nameof(Op.Record) => (TextKey.HumanOperationRecorded, TextKey.HumanResultRecorded),
        _ => null,
    };
}
