using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Changes exactly one setting of a pair.</summary>
public sealed record PairUpdate([property: JsonRequired] string Id, IgnoreRule[]? Ignores = null, bool? NewFilesOnlineOnly = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? DropboxIcon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PairUpdate.RuleChange? IgnoreRuleDelta = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FixWindowsNames = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IgnoreRule[]? OriginalIgnores = null)
{
    // An opening list qualifies a replacement; it is not a separate change.
    internal bool ValidChange() => (OriginalIgnores == null || Ignores != null) &&
        (Name != null ? 1 : 0) + (Ignores != null ? 1 : 0) + (IgnoreRuleDelta != null ? 1 : 0) +
        (DropboxIcon.HasValue ? 1 : 0) + (NewFilesOnlineOnly.HasValue ? 1 : 0) + (FixWindowsNames != null ? 1 : 0) == 1 &&
        Ignores?.Any(i => i?.Value == null) != true && OriginalIgnores?.Any(i => i?.Value == null) != true &&
        (IgnoreRuleDelta == null || IgnoreRuleDelta.Rule?.Value != null);

    /// <summary>The FixWindowsNames choices: as in the app setting, on, off.</summary>
    public const string AsApp = "app", On = "on", Off = "off";

    /// <summary>Adds or removes one ignore rule without replacing unrelated rules.</summary>
    public sealed record RuleChange([property: JsonRequired] IgnoreRule Rule, [property: JsonRequired] bool Added);
}
