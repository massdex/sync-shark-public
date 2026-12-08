namespace SyncShark.Cli.Shared.Api;

public sealed record Page<T>(IReadOnlyList<T> Items, string? Next);
