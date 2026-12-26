using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Lists or restores a settings copy. Preview with the absolute Path of the file changes nothing and replies its <see cref="RestoreList"/>. That list as Listed, without the Path, restores
/// exactly what was listed. Pair and Local together add only that pair, using the folder while its saved one is missing. The reply then has a row for each pair, and for each drive that
/// could not be set up.</summary>
public sealed record BackupRestore(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Preview = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Pair = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Local = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RestoreList? Listed = null);
