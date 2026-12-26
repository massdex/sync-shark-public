using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Exclusive byte boundary. Null starts a request at the tail, or ends a reply at the beginning.</summary>
public sealed record OlderPage(long? Before = null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Search=false);
