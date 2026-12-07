using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

internal sealed partial class HostApi
{
    private static PairRules ApplyIgnoreRule(PairRules current, PairUpdate.RuleChange change)
    {
        if (change.Rule?.Value == null) throw new ArgumentException(nameof(change.Rule));
        if (change.Added) return current with { Ignores = IgnoreRule.Normalize([..current.Ignores, change.Rule]) };
        var rule = IgnoreRule.Normalize([change.Rule])[0];
        return current with { Ignores = current.Ignores.Where(existing => existing != rule).ToArray() };
    }
}
