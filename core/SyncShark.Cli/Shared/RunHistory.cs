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
    public string Line() => LogLine.Of(nameof(RunEventKind.Stage), nameof(RunHistory), "", JsonSerializer.Serialize(this), Outcome == Running ? LogLine.InProgressOutcome : LogLine.EndedOutcome);
    public static RunHistory? Read(RunEvent item) => item.Kind == RunEventKind.Stage && item.What == nameof(RunHistory)
        ? JsonSerializer.Deserialize<RunHistory>(item.Detail) ?? throw new FormatException(nameof(RunHistory)) : null;
    public bool InWindow(DateTimeOffset? at, DateTimeOffset? since, DateTimeOffset? until, bool stillOpen) => !(Start >= until) && (stillOpen || !(at < since));
    public RunHistory Count(RunEvent item) => item.Kind == RunEventKind.Failed || item.Kind == RunEventKind.Effect && item.Outcome == Failure
        ? this with { Failed = Failed + 1 } : Category(item) switch {
            Upload => this with { Uploads = Uploads + 1 }, Download => this with { Downloads = Downloads + 1 },
            Deletion => this with { Deletions = Deletions + 1 }, Move => this with { Moves = Moves + 1 }, _ => this };
    public static int Category(RunEvent item) => item.Kind != RunEventKind.Effect || item.Outcome == Failure ? -1 : item.What switch {
        nameof(Op.Upload)=>Upload, nameof(Op.Download)=>Download, nameof(Op.DeleteLocal) or nameof(Op.DeleteRemote)=>Deletion,
        _ when MoveOperation.IsMove(item.What)=>Move, _=>-1 };
}
