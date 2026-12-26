extern alias realhost;
using SyncShark.Core.Contracts;
using Plan = realhost::SyncShark.Host.FolderStatePlan;
using PlanChange = realhost::SyncShark.Cli.Shared.Api.FolderStateChange;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Asks the real host's owners for folder outcomes and first-sync choices, so the sample host keeps no rules of its own.</summary>
internal static class HostRules
{
    private static readonly EngineSettings Settings = SettingsParser.Load();

    /// <summary>The whole pair's first sync with the choices of one request; the host refuses what it refuses.</summary>
    internal static FirstSyncRange FirstSync(string? differs, string? oneSide)
    {
        var (rule, side) = Plan.Choices(differs, oneSide, Settings);
        return new("", rule, side);
    }

    /// <summary>Plans the rows as one Save on the pair's rules; <paramref name="stored"/> gives the item's stored row, if it has one.</summary>
    internal static FolderStates Folders(PairDef pair, IEnumerable<FolderStateChange> rows, Func<string, ItemRow?> stored, Func<string, IReadOnlyList<string>> children)
    {
        var changes = rows.Select(row => new PlanChange(PathNames.NormalizeCommandPath(row.Path), row.State, row.Differs, row.OneSide, row.Notice, row.Outcome)).ToArray();
        var (rules, _, planned) = Plan.Evaluate(changes, Settings, pair, changes.Select(change => stored(change.Path)).OfType<ItemRow>(), DateTimeOffset.UtcNow, caughtUp: true, children);
        return new([.. planned.Select(o => new FolderStateOutcome(o.Path, o.Stored, o.Displayed, o.Appeared, o.State, o.Outcome, o.Files, o.Bytes, o.Counts, o.Reachable, o.Replaced))],
            rules with { Removals = [.. rules.Removals.Where(removal => !removal.Started)] }); // One that has started is finished at once here; one that waits for a sync stays.
    }
}
