using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>A connected account with optional display name, Dropbox space usage, plan and identity verification result.
/// Pairs is true for a Google Drive account that a pair can use, and left out otherwise.</summary>
public sealed record AccountInfo(string Id, string? DisplayName = null, ulong? UsedBytes = null, ulong? TotalBytes = null, string? AccountType = null, string? Provider = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Verified = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Pairs = null);
