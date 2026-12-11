using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for pair.setExclusion: every changed folder of one Save in one call; Preview reports outcomes and counts and writes nothing.
/// A Preview of a whole notice group names GroupBy, Group and Search, as item.list does, with the target State and no Rows.</summary>
public sealed record SetExclusion([property: JsonRequired] string Id, [property: JsonRequired] IReadOnlyList<FolderStateChange> Rows, bool Preview = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Group = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? State = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Search = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string,string[]>? Siblings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SyncShark.Core.Contracts.RootIds? ExpectedRoots = null)
{
    public const string Remote = "remote";
}
