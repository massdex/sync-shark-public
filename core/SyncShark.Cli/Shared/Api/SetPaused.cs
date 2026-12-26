using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Pauses or resumes one pair, or every pair without an Id; ResumeAt ends a pause by itself.</summary>
public sealed record SetPaused([property: JsonRequired] bool Paused, string? Id = null, DateTimeOffset? ResumeAt = null);
