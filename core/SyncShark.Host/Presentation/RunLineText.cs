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
        ? ClientText.Format(ClientKey.HomeLastFullRepair, pair.Definition.Name, LocalTime(at), span.Outcome is {} outcome ? Outcome(outcome) : ClientText.Get(ClientKey.NotAvailableYet))
        : ClientText.Get(pair.HistoryReadable ? ClientKey.NoRepairYet : ClientKey.NotAvailableYet);

    /// <summary>The name of the file that changed or failed; null for a folder or a line about no one file.</summary>
    public static string? FileName(RunLine line) => (line.IsPerFile || line.Event.Kind == RunEventKind.Failed && ActivityMatch.Tried(line.Event).Length != 0) &&
        !ActivityMatch.IsFolder(line.Event) ? PathNames.Name(line.Event.Path) : null;

    /// <summary>The icon key: folder, file or info.</summary>
    public static string Icon(RunLine line) => ActivityMatch.IsFolder(line.Event) ? "folder" : FileName(line) != null ? "file" : "info";

    /// <summary>The status mark a run line shows; none for an event. An AutoSync that goes on watches, which is no work.</summary>
    public static TrayState? Mark(RunHistory? run) => run?.Outcome switch {
        null => null, RunHistory.Completed => TrayState.Watching, RunHistory.Running => run.IsAutoSync ? TrayState.Watching : TrayState.Working,
        RunHistory.Paused => TrayState.Paused, LogLine.Stopped or RunHistory.ServiceStopped or RunHistory.Quit => TrayState.Off, _ => TrayState.NeedsAttention };

    /// <summary>The run kind, the changed item's name, or the event's own title.</summary>
    public static string Title(RunLine line, RunHistory? run) => run != null ? ClientText.Get(run.IsAutoSync ? ClientKey.RunKindAutoSync : ClientKey.RunKindRepair) :
        (line.IsPerFile || line.Event.Kind == RunEventKind.Failed) && line.Event.Path.Length != 0 ? PathNames.Name(line.Event.Path) :
        line.Event.Kind switch { RunEventKind.Wait => ClientText.Get(ClientKey.SyncWaitingTitle), RunEventKind.Failed => ClientText.Get(ClientKey.ActivityFailureTitle), _ => line.Event.What };

    /// <summary>The recorded file size; none for a folder or an unrecorded size.</summary>
    public static string? Size(RunLine line) => line.IsWorking
        ? line.Fraction.HasValue ? ClientText.Format(ClientKey.TransferSize,ClientText.FormatSize((ulong)line.BytesDone!.Value),ClientText.FormatSize((ulong)line.Event.Size!.Value)) : null
        : !ActivityMatch.IsFolder(line.Event) && line.Event.Size is long bytes && bytes >= 0 ? ClientText.FormatSize((ulong)bytes) : null;

    /// <summary>What the event did, given the client's device and bin words, or how the run went.</summary>
    public static string Subtitle(RunLine line, RunHistory? run, string device, string bin) => line.IsWorking
        ? ClientText.Find("Active" + RunEventText.DisplayOperation(line.Event),device,bin) ?? ClientText.Get(ClientKey.Working)
        : run == null ? RunEventText.ActionText(line.Event, device, bin) : Went(run) ?? Outcome(run) + ": " + Counts(run);

    // Totals are written at the end, so a run without an end has none. A completed run needs no word beside its totals.
    private static string? Went(RunHistory run) => run.IsRunning && run.IsAutoSync ? ClientText.Format(ClientKey.RunWatchingSince, LocalTime(run.Start))
        : run.IsRunning || run.Outcome == RunHistory.Unexpected ? Outcome(run) : Mark(run) == TrayState.Watching ? Counts(run) : null;

    /// <summary>The event's detail, or what started the run.</summary>
    public static string Detail(RunLine line, RunHistory? run) => run == null ? line.Event.Detail : Trigger(run);

    /// <summary>Whether the run was requested or automatic.</summary>
    public static string Trigger(RunHistory run) => ClientText.Get(run.Trigger == LogLine.Requested ? ClientKey.RunRequested : ClientKey.RunAutomatic);

    /// <summary>How the run ended, or that it is running or ended unexpectedly.</summary>
    public static string Outcome(RunHistory run) => Outcome(run.Outcome);
    private static string Outcome(string outcome) => ClientText.Get(outcome switch {
        LogLine.Stopped=>ClientKey.RunOutcomeStopped,RunHistory.Completed=>ClientKey.RunOutcomeCompleted,RunHistory.Running=>ClientKey.RunOutcomeRunning,RunHistory.Failure=>ClientKey.RunOutcomeFailed,
        RunHistory.Paused=>ClientKey.RunOutcomeStoppedByPause,RunHistory.ServiceStopped=>ClientKey.RunOutcomeStoppedByHostStop,RunHistory.Quit=>ClientKey.Quit,_=>ClientKey.RunUnexpected });

    /// <summary>The run's totals that are not zero, failures first; not available while it runs or after it ended unexpectedly.</summary>
    public static string Counts(RunHistory run)
    {
        if (run.Outcome is RunHistory.Running or RunHistory.Unexpected) return ClientText.Get(ClientKey.NotAvailableYet);
        (ClientKey Text, long Count)[] totals = [(ClientKey.RunFailed,run.Failed),(ClientKey.RunUploaded,run.Uploads),(ClientKey.RunDownloaded,run.Downloads),(ClientKey.RunDeleted,run.Deletions),(ClientKey.RunMoved,run.Moves)];
        var counted = string.Join(", ",totals.Where(t => t.Count != 0).Select(t => ClientText.Format(t.Text,t.Count)));
        return counted.Length != 0 ? counted : ClientText.Get(ClientKey.RunNoChanges);
    }
}
