namespace SyncShark.Cli.Shared.Api;

public sealed record RepairSpan(string Log, long Start, long? End = null, DateTimeOffset? EndTime = null, bool? Successful = null, DateTimeOffset? StartTime = null);
