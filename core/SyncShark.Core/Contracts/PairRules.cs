using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

public sealed record PairRules(IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NewFilesOnlineOnly = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DropboxIcon = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Paused = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ResumeAt = null,
    IReadOnlyList<FirstSyncRange>? FirstSyncs = null, IReadOnlyList<PendingRemoval>? Removals = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FirstSynced = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FixWindowsNames = null)
{
    // FirstSynced: the whole pair's first sync has completed once. Starting over does not undo it, so the pair's account stays fixed.
    /// <summary>Pending first syncs; empty when none.</summary>
    public IReadOnlyList<FirstSyncRange> FirstSyncs { get; init; } = FirstSyncs ?? [];
    /// <summary>Confirmed removals not yet finished; empty when none.</summary>
    public IReadOnlyList<PendingRemoval> Removals { get; init; } = Removals ?? [];

    /// <summary>Whether this pair renames names Windows cannot use in Dropbox by itself: its own choice, otherwise the app setting.</summary>
    public bool FixesNames(bool app) => FixWindowsNames ?? app;

    public PrefixSet ExcludedPaths()
    {
        var paths = new PrefixSet();
        foreach (var rule in Exclusions) paths.Add(PathNames.Key(rule.Path));
        return paths;
    }
}
