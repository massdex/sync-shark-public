using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>Updates a full pair snapshot from host watch replies.</summary>
public static class PairStatusUpdates
{
    /// <summary>Whether full status changed after the generation the client holds.</summary>
    public static bool NeedsFullStatus(Wake wake, long fullStatusGeneration) =>
        wake.LastStatusChange > fullStatusGeneration;

    /// <summary>The live map contains all running pairs, so an absent ID means stopped.</summary>
    public static PairInfo[] MergeLive(IReadOnlyCollection<PairInfo> rows, IReadOnlyDictionary<string, PairLiveStatus> livePairs) =>
        rows.Select(p => {
            var live = livePairs.GetValueOrDefault(p.Definition.Id);
            var phase = live == null && !p.Running && p.Definition.Rules.Paused ? p.Phase : live?.Phase;
            return Live(p, live != null, live?.Activity, phase, live != null && p.CanCancelRepair, live?.ObservationAttached ?? false);
        }).ToArray();

    /// <summary>Refreshes matching rows from definition-only pages without losing full status facts.</summary>
    public static PairInfo[] MergeLight(IReadOnlyCollection<PairInfo> rows, IEnumerable<PairInfo> definitionOnlyRows)
    {
        var byId = definitionOnlyRows.ToDictionary(p => p.Definition.Id);
        return rows.Select(p => byId.TryGetValue(p.Definition.Id, out var live) ? Live(p, live.Running, live.Activity, live.Phase,
            live.CanCancelRepair, live.ObservationAttached) with { HoldReason = live.HoldReason } : p).ToArray();
    }

    // Every live fact, for both sources: a new one that a source leaves out does not compile.
    private static PairInfo Live(PairInfo pair, bool running, PairActivityInfo? activity, string? phase, bool canCancelRepair, bool? observationAttached) =>
        pair with { Running = running, Activity = activity, Phase = phase, CanCancelRepair = canCancelRepair, ObservationAttached = observationAttached };
}
