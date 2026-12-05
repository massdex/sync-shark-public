namespace SyncShark.Cli.Shared.Api;

/// <summary>A connected account and its display name when known.</summary>
public sealed record AccountInfo(string Id, string? DisplayName = null);
