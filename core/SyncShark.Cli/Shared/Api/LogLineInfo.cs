namespace SyncShark.Cli.Shared.Api;

public sealed record LogLineInfo(DateTimeOffset At, RunEvent Event);
