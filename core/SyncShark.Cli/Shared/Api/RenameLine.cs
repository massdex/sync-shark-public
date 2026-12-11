using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One line of item.rename: the notice it was asked for (Path is the stored path, Notice its reason) and, once previewed, the
/// Target the rename changes, that target's recorded Dropbox Id, its NewName and the Outcome word of the checks.</summary>
public sealed record RenameLine([property: JsonRequired] string Path, [property: JsonRequired] string Notice,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Target = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NewName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null);
