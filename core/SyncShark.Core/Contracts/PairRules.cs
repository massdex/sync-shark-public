namespace SyncShark.Core.Contracts;

public sealed record PairRules(IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores);
