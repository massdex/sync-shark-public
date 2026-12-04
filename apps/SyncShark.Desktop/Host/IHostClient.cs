using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Status, explicit start and structured run reads where supported by the host.</summary>
public interface IHostClient
{
    /// <summary>The host reports that status or run data may have changed (M1/D5).</summary>
    event EventHandler? HostChanged;

    /// <summary>Newly observed lines, identified by run and sequence.</summary>
    event EventHandler<LiveLinesEventArgs>? LiveLinesReceived;

    /// <summary>M1: the host and every pair, and a change signal through <see cref="HostChanged"/>.</summary>
    Task<StatusRead> GetStatusAsync(CancellationToken cancellationToken);

    /// <summary>The active fixture log when its identity is available independently of Repair spans.</summary>
    string? ActiveLog => null;

    /// <summary>M7: a pair's recent runs.</summary>
    Task<ApiResult> GetRecentRunsAsync(string pairId, CancellationToken cancellationToken);

    /// <summary>Publish each intermediate page, stopping if it is stale; return the final page or read failure.</summary>
    Task<ApiResult> GetRunLinesAsync(string runId, RunLineDetail detail,
        CancellationToken cancellationToken, Func<LinePage,Task<bool>> more);

    /// <summary>
    /// M11: start an absent host and learn ready, ready-but-refused, failed or uncertain. An
    /// uncertain result means the request may have started the host but no answer arrived; it is
    /// distinct from a confirmed failure and must not be resent.
    /// </summary>
    Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken);
}
