using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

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

    internal static readonly (FirstRunPolicy Policy, string Word)[] DiffersChoices = [
        (FirstRunPolicy.NewestWins, OptionKeys.NewestValue), (FirstRunPolicy.LocalWins, OptionKeys.PcValue), (FirstRunPolicy.DropboxWins, OptionKeys.DropboxValue)];
    internal static readonly (OneSidePolicy Policy, string Word)[] OneSideChoices = [
        (OneSidePolicy.KeepEverything, FolderStateChange.Keep), (OneSidePolicy.RespectDeletes, FolderStateChange.Respect), (OneSidePolicy.MatchExactly, FolderStateChange.Match)];

    internal static T Policy<T>((T Policy, string Word)[] choices, string word) {
        foreach (var choice in choices) if (choice.Word == word) return choice.Policy;
        throw new ArgumentException(nameof(word));
    }

    /// <summary>The state word for a stored state; no rule (null) is Synced.</summary>
    internal static string Word(Kept? kept) => kept switch {
        null => Synced, Kept.Both => NotSynced, Kept.Local => PcOnly, _ => DropboxOnly };

    /// <summary>A one-side folder whose emptied side holds something again may go to either side (D* or P*); otherwise not straight across.
    /// A notice row offers only the notice actions' states, which never include Only on this PC.</summary>
    internal static string[] Reachable(string displayed, bool notice) {
        string[] states = displayed is Synced or NotSynced
            ? [Synced, NotSynced, PcOnly, DropboxOnly]
            : [Synced, NotSynced, displayed];
        return notice ? [.. states.Where(state => state != PcOnly)] : states;
    }

    /// <summary>The stored rules strictly under a folder, which a one-side change replaces.</summary>
    internal static string[] Descendants(IReadOnlyList<Exclusion> rules, string key) =>
        rules.Where(rule => PathNames.IsUnderKey(PathNames.Key(rule.Path), key)).Select(rule => rule.Path).ToArray();
}
