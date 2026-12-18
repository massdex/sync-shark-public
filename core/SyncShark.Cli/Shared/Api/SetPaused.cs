namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for SetPaused.</summary>
public sealed record SetPaused([property: System.Text.Json.Serialization.JsonRequired] bool Paused, string? Id = null, DateTimeOffset? ResumeAt = null);
