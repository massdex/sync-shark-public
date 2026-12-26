using System.Text.Json;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

/// <summary>A run boundary in pair history; an end carries its start so bounded reads can stand alone.</summary>
public sealed record RunHistory(string Kind, string Trigger, DateTimeOffset Start, string Outcome, long Uploads = 0, long Downloads = 0, long Deletions = 0, long Moves = 0, long Failed = 0)
{
    public const string AutoSync = "AutoSync", Repair = "Repair", Running = "Running", Completed = "Completed", Failure = "Failed",
        Paused = "Paused", ServiceStopped = "ServiceStopped", Quit = "Quit", Unexpected = "Unexpected";
    /// <summary>The completed-effect categories <see cref="Category"/> returns, numbered from 0, each one run total.</summary>
    public const int Upload = 0, Download = 1, Deletion = 2, Move = 3;
    /// <summary>Whether a word names one of the two kinds of run.</summary>
    internal static bool IsKind(string kind) => kind is AutoSync or Repair;
    /// <summary>Whether this is the lasting sync of a pair rather than one Repair.</summary>
    internal bool IsAutoSync => Kind == AutoSync;
    /// <summary>Whether this is a start whose end is not recorded in it.</summary>
    internal bool IsRunning => Outcome == Running;
    /// <summary>The log line that records this boundary.</summary>
    public string Line() => LogLine.Of(nameof(RunEventKind.Stage), nameof(RunHistory), "", JsonSerializer.Serialize(this), Outcome == Running ? LogLine.InProgressOutcome : LogLine.EndedOutcome);
    /// <summary>The boundary a log line records, or null for any other line; a damaged one throws.</summary>
    public static RunHistory? Read(RunEvent item) => item.Kind == RunEventKind.Stage && item.What == nameof(RunHistory)
        ? JsonSerializer.Deserialize<RunHistory>(item.Detail) is { } run && IsKind(run.Kind) ? run : throw new FormatException(nameof(RunHistory)) : null;
    /// <summary>Whether the run overlaps the period; a run still open has no end yet.</summary>
    public bool InWindow(DateTimeOffset? at, DateTimeOffset? since, DateTimeOffset? until, bool stillOpen) => !(Start >= until) && (stillOpen || !(at < since));
    /// <summary>These totals with one more line counted.</summary>
    public RunHistory Count(RunEvent item) => item.Kind == RunEventKind.Failed || item.Kind == RunEventKind.Effect && item.Outcome == Failure
        ? this with { Failed = Failed + 1 } : Category(item) switch {
            Upload => this with { Uploads = Uploads + 1 }, Download => this with { Downloads = Downloads + 1 },
            Deletion => this with { Deletions = Deletions + 1 }, Move => this with { Moves = Moves + 1 }, _ => this };
    /// <summary>The total a line counts towards, or -1 for none.</summary>
    public static int Category(RunEvent item) => item.Kind != RunEventKind.Effect || item.Outcome == Failure ? -1 : item.What switch {
        nameof(Op.Upload)=>Upload, nameof(Op.Download)=>Download, nameof(Op.DeleteLocal) or nameof(Op.DeleteRemote)=>Deletion,
        _ when MoveOperation.IsMove(item.What)=>Move, _=>-1 };
}
