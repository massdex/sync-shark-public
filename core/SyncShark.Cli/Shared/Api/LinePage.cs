namespace SyncShark.Cli.Shared.Api;

public sealed record LinePage(IReadOnlyList<LogLineInfo> Items, long Position, long? Next);
