using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for item.rename: renames in Dropbox the names Windows cannot use. Preview takes notice rows (Rows, or a whole group
/// named by GroupBy, Group and Search as item.list names it) and replies one line per target with its outcome; Swap names the Part and its
/// Replacement. Confirm takes only the lines the last Preview admitted and replies a <see cref="NoticeActionResult"/>.</summary>
public sealed record ItemRename([property: JsonRequired] string Pair, [property: JsonRequired] IReadOnlyList<RenameLine> Rows, bool Preview = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Group = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Part = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Replacement = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Search = null);
