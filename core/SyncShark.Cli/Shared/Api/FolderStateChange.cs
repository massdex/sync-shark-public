using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One folder's chosen state; State null reports the folder without changing it. Differs and OneSide apply to Sync again of a Not synced folder (app default when omitted).
/// With Notice, Path is the stored path and the row acts only while it still holds that notice reason; Outcome is the outcome word its preview showed.</summary>
public sealed record FolderStateChange([property: JsonRequired] string Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? State = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Differs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OneSide = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Notice = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null)
{
    public const string Synced = "synced", PcOnly = "pc", DropboxOnly = "dropbox", NotSynced = "both";
    public const string Keep = "keep", Respect = "respect", Match = "match";
}
