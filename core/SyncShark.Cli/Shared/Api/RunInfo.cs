namespace SyncShark.Cli.Shared.Api;

public sealed record RunInfo(string Log, DateTime CreationUtc, bool Current,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? PreviousUtc = null);
