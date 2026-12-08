namespace SyncShark.Cli.Shared.Api;

/// <summary>A connected account with optional display name, Dropbox space usage and plan.</summary>
public sealed record AccountInfo(string Id, string? DisplayName = null, ulong? UsedBytes = null, ulong? TotalBytes = null, string? AccountType = null, string? Provider = null);
