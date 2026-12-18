namespace SyncShark.Cli.Shared.Api;

/// <summary>Exclusive byte boundary. Null starts a request at the tail, or ends a reply at the beginning.</summary>
public sealed record OlderPage(long? Before = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Search=false);
