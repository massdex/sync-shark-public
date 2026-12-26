namespace SyncShark.Core.Loop;

/// <summary>What a running pair shows of itself; a change of it makes every client read the full status again.</summary>
/// <param name="PairId">The pair's ID.</param>
/// <param name="Phase">What the pair is doing.</param>
/// <param name="LastRepairEnd">When this run's last completed whole-pair Repair ended.</param>
/// <param name="ObservationAttached">Whether changes on this device are being observed.</param>
public sealed record PairStatus(string PairId, PairPhase Phase, DateTimeOffset? LastRepairEnd, bool ObservationAttached = false)
{
    /// <summary>Whether the current user scan still accepts cancellation before saving.</summary>
    public bool CanCancelRepair { get; init; }
}
