using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One kept log of a pair; Current marks the one still being written.</summary>
public sealed record RunInfo(string Log, DateTime CreationUtc, bool Current,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? PreviousUtc = null);
