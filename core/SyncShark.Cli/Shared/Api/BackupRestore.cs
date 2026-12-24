using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Restores the settings copy at this absolute file path. Preview changes nothing and replies the list to confirm, with the file's
/// SHA-256 as its next; sent back as Hash, it stops a file changed since. Pair and Local together add only that pair, using the folder
/// while its saved one is missing. The reply has a row for each pair, and for each drive that could not be set up.</summary>
public sealed record BackupRestore([property: JsonRequired] string Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hash = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Pair = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Local = null);
