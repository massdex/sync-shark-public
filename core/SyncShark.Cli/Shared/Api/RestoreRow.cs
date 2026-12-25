using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One line of a restore: its status and the sentence to show, with the saved pair ID and name when it concerns one.</summary>
public sealed record RestoreRow([property: JsonRequired] string Status, [property: JsonRequired] string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Pair = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null);
