using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

public sealed record PairRules(IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NewFilesOnlineOnly = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DropboxIcon = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Paused = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ResumeAt = null)
{
    public PrefixSet ExcludedPaths()
    {
        var paths = new PrefixSet();
        foreach (var rule in Exclusions) paths.Add(PathNames.Key(rule.Path));
        return paths;
    }
}
