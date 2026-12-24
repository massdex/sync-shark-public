using System.Globalization;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The words, icon key and status mark of one activity line: a file change or event, or, given its <see cref="RunHistory"/>, a run's start or end.
/// </summary>
public static class RunLineText
{
    /// <summary>A time in the activity's long local form, or "unavailable".</summary>
    public static string LocalTime(DateTimeOffset? time) => time?.ToLocalTime().ToString("ddd d MMM yyyy HH:mm", CultureInfo.CurrentCulture) ?? ClientText.Get(ClientKey.Unavailable);

    /// <summary>The pair's last ended full Repair, with its time and outcome, or that there is none or it cannot be read yet.</summary>
    public static string LastRepair(PairInfo pair) => pair.LastEndedFull is {EndTime: {} at} span
        ? ClientText.Format("HomeLastFullRepair", pair.Definition.Name, LocalTime(at), ClientText.Get(span.Successful switch { true => "RunOutcomeCompleted", false => "RunOutcomeFailed", _ => "NotAvailableYet" }))
        : ClientText.Get(pair.HistoryReadable ? "NoRepairYet" : "NotAvailableYet");

    /// <summary>The changed file's name; null for a folder or a line about no one file.</summary>
    public static string? FileName(RunLine line) => line.IsPerFile && !ActivityMatch.IsFolder(line.Event) ? Path.GetFileName(line.Event.Path) : null;

    /// <summary>The icon key: folder, file or info.</summary>
    public static string Icon(RunLine line) => ActivityMatch.IsFolder(line.Event) ? "folder" : FileName(line) != null ? "file" : "info";

    /// <summary>The status mark a run line shows; none for an event.</summary>
    public static TrayState? Mark(RunHistory? run) => run?.Outcome switch {
        null => null, RunHistory.Completed => TrayState.Watching, RunHistory.Running => TrayState.Working,
        RunHistory.Paused => TrayState.Paused, LogLine.Stopped or RunHistory.ServiceStopped or RunHistory.Quit => TrayState.Off, _ => TrayState.NeedsAttention };

    /// <summary>The run kind, the changed item's name, or the event's own title.</summary>
    public static string Title(RunLine line, RunHistory? run) => run != null ? ClientText.Get(run.Kind == RunHistory.AutoSync ? ClientKey.RunKindAutoSync : ClientKey.RunKindRepair) :
        (line.IsPerFile || line.Event.Kind == RunEventKind.Failed) && line.Event.Path.Length != 0 ? Path.GetFileName(line.Event.Path) :
        line.Event.Kind switch { RunEventKind.Wait => ClientText.Get(ClientKey.SyncWaitingTitle), RunEventKind.Failed => ClientText.Get(ClientKey.ActivityFailureTitle), _ => line.Event.What };

    /// <summary>The recorded file size; none for a folder or an unrecorded size.</summary>
    public static string? Size(RunLine line) => line.IsWorking
        ? line.Fraction.HasValue ? ClientText.Format(ClientKey.TransferSize,ClientText.FormatSize((ulong)line.BytesDone!.Value),ClientText.FormatSize((ulong)line.Event.Size!.Value)) : null
        : !ActivityMatch.IsFolder(line.Event) && line.Event.Size is long bytes && bytes >= 0 ? ClientText.FormatSize((ulong)bytes) : null;

    /// <summary>What the event did, given the client's device and bin words, or the run's outcome and counts.</summary>
    public static string Subtitle(RunLine line, RunHistory? run, string device, string bin) => line.IsWorking
        ? ClientText.Find("Active" + RunEventText.DisplayOperation(line.Event),device,bin) ?? ClientText.Get(ClientKey.Working)
        : run == null ? RunEventText.ActionText(line.Event, device, bin) : Outcome(run) + ": " + Counts(run);

    /// <summary>The event's detail, or what started the run.</summary>
    public static string Detail(RunLine line, RunHistory? run) => run == null ? line.Event.Detail : Trigger(run);

    /// <summary>Whether the run was requested or automatic.</summary>
    public static string Trigger(RunHistory run) => ClientText.Get(run.Trigger == LogLine.Requested ? ClientKey.RunRequested : ClientKey.RunAutomatic);

    /// <summary>How the run ended, or that it is running or ended unexpectedly.</summary>
    public static string Outcome(RunHistory run) => ClientText.Get(run.Outcome switch {
        LogLine.Stopped=>ClientKey.RunOutcomeStopped,RunHistory.Completed=>ClientKey.RunOutcomeCompleted,RunHistory.Running=>ClientKey.RunOutcomeRunning,RunHistory.Failure=>ClientKey.RunOutcomeFailed,
        RunHistory.Paused=>ClientKey.RunOutcomeStoppedByPause,RunHistory.ServiceStopped=>ClientKey.RunOutcomeStoppedByHostStop,RunHistory.Quit=>ClientKey.Quit,_=>ClientKey.RunUnexpected });

    /// <summary>The run's totals; not available while it runs or after it ended unexpectedly.</summary>
    public static string Counts(RunHistory run) => run.Outcome is RunHistory.Running or RunHistory.Unexpected ? ClientText.Get(ClientKey.NotAvailableYet) : ClientText.Format(ClientKey.RunCounts,run.Uploads,run.Downloads,run.Deletions,run.Moves,run.Failed);
}
