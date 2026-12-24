using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Restores the settings copy at this absolute file path. Preview changes nothing and replies the list to confirm. Pair and Local together add only that pair, using the folder
/// while its saved one is missing. The reply has a row for each pair, and for each drive that could not be set up.</summary>
public sealed record BackupRestore([property: JsonRequired] string Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Pair = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Local = null);
