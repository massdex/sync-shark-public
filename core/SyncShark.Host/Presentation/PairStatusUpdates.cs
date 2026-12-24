using SyncShark.Cli.Shared.Api;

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
            return p with { Activity = live?.Activity, Phase = live?.Phase, Running = live != null, CanCancelRepair = live != null && p.CanCancelRepair, ObservationAttached = live?.ObservationAttached ?? false };
        }).ToArray();

    /// <summary>Refreshes matching rows from definition-only pages without losing full status facts.</summary>
    public static PairInfo[] MergeLight(IReadOnlyCollection<PairInfo> rows, IEnumerable<PairInfo> definitionOnlyRows)
    {
        var byId = definitionOnlyRows.ToDictionary(p => p.Definition.Id);
        return rows.Select(p => byId.TryGetValue(p.Definition.Id, out var live) ? p with {
            Activity = live.Activity, Phase = live.Phase, Running = live.Running, CanCancelRepair = live.CanCancelRepair,
            HoldReason = live.HoldReason, ObservationAttached = live.ObservationAttached } : p).ToArray();
    }
}
