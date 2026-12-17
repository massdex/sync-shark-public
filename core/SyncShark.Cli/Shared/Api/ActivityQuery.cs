using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>The selected history, independent of either client’s controls and row templates.</summary>
public sealed record ActivityQuery(
    [property: JsonRequired] DateTime Since,
    [property: JsonRequired] DateTime Until,
    [property: JsonRequired] string Show,
    [property: JsonRequired] string Search,
    [property: JsonRequired] HashSet<string> Operations,
    [property: JsonRequired] HashSet<FileGroup> Types,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HistoryPath? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Category = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RunHistory? Span = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SpanEnd = null);
