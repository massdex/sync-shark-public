using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>An empty path requests the pair root.</summary>
public sealed record FolderChildren([property: JsonRequired] string Pair, [property: JsonRequired] string Side, [property: JsonRequired] string Path,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Paged = false);
