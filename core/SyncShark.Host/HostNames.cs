using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

// Names Windows cannot use: the manual renames a pair's turn runs.
internal sealed class HostNames(Host host)
{
    /// <summary>Queues the renames for the running pair's next ordered turn; a pair that is not running refuses them.</summary>
    internal Task<IReadOnlyList<RenameOutcome>?> Rename(PairDef pair, IReadOnlyList<Rename> renames, CancellationToken ct) => host.Active(pair).RenameAsync(renames, ct);
}
