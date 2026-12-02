using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

public sealed record PairRules(IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NewFilesOnlineOnly = false);
