namespace SyncShark.Cli.Shared.Api;

public sealed record RunList([property: System.Text.Json.Serialization.JsonRequired] string Pair, string? After = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null);
