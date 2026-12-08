using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for pair.setExclusion: every changed folder of one Save in one call; Preview reports outcomes and counts and writes nothing.</summary>
public sealed record SetExclusion([property: JsonRequired] string Id, [property: JsonRequired] IReadOnlyList<FolderStateChange> Rows, bool Preview = false)
{
    public const string Remote = "remote";
}

/// <summary>One folder's chosen state; State null reports the folder without changing it. Differs and OneSide apply to Sync again of a Not synced folder (app default when omitted).</summary>
public sealed record FolderStateChange([property: JsonRequired] string Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? State = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Differs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OneSide = null)
{
    public const string Synced = "synced", PcOnly = "pc", DropboxOnly = "dropbox", NotSynced = "both";
    public const string Keep = "keep", Respect = "respect", Match = "match";
}
