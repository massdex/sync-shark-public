namespace SyncShark.Cli.Shared.Api;

/// <summary>Locates one full Repair in a run log, including an unfinished Repair.</summary>
/// <param name="Log">Run log identifier.</param>
/// <param name="Start">Byte offset of the start record.</param>
/// <param name="End">Exclusive end offset, absent while the Repair is running.</param>
/// <param name="EndTime">Time of the end record, when known.</param>
/// <param name="Outcome">How the Repair ended, in the words of <see cref="RunHistory"/>; absent while it is running.</param>
/// <param name="StartTime">Time of the start record, when known.</param>
public sealed record RepairSpan(string Log, long Start, long? End = null, DateTimeOffset? EndTime = null, string? Outcome = null, DateTimeOffset? StartTime = null);
