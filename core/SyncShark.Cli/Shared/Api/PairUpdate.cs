using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for PairUpdate.</summary>
public sealed record PairUpdate([property: JsonRequired] string Id, IgnoreRule[]? Ignores = null, bool? NewFilesOnlineOnly = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? DropboxIcon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PairUpdate.RuleChange? IgnoreRuleDelta = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FixWindowsNames = null)
{
    /// <summary>The FixWindowsNames choices: as in the app setting, on, off.</summary>
    public const string AsApp = "app", On = "on", Off = "off";

    /// <summary>Adds or removes one ignore rule without replacing unrelated rules.</summary>
    public sealed record RuleChange([property: JsonRequired] IgnoreRule Rule, [property: JsonRequired] bool Added);
}
