namespace SyncShark.Cli.Shared.Api;

public sealed record ItemInfo(string? Path, string? Code = null, string? Text = null, int? Attempts = null, long? NextRetryMs = null, string[]? Actions = null, string? Version = null, string? Residency = null, string? Side = null, bool? LastObserved = null, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? Count = null);
