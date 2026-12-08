using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for pair.setExclusion: every changed folder of one Save in one call; Preview reports outcomes and counts and writes nothing.</summary>
public sealed record SetExclusion([property: JsonRequired] string Id, [property: JsonRequired] IReadOnlyList<FolderStateChange> Rows, bool Preview = false)
{
    public const string Remote = "remote";
}
