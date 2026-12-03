namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for PairUpdate.</summary>
public sealed record PairUpdate([property: System.Text.Json.Serialization.JsonRequired] string Id, bool? Enabled = null, IgnoreRule[]? Ignores = null, bool? NewFilesOnlineOnly = null);
