using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Optional in-memory status, start and run fixtures, separate from the released command port.</summary>
public interface IHostClient
{
    /// <summary>The host reports that status or run data may have changed (M1/D5).</summary>
    event EventHandler? HostChanged;

    /// <summary>Newly observed lines, identified by run and sequence.</summary>
    event EventHandler<LiveLinesEventArgs>? LiveLinesReceived;

    /// <summary>M1: the host and every pair, and a change signal through <see cref="HostChanged"/>.</summary>
    Task<HostStatusResult> GetStatusAsync(CancellationToken cancellationToken);

    /// <summary>M7: a pair's recent runs.</summary>
    Task<RecentRunsResult> GetRecentRunsAsync(string pairId, CancellationToken cancellationToken);

    /// <summary>All retained lines in the selected detail, or the host’s read failure.</summary>
    Task<RunLinesResult> GetRunLinesAsync(string runId, RunLineDetail detail,
        CancellationToken cancellationToken);

    /// <summary>
    /// M11: start an absent host and learn ready, ready-but-refused, failed or uncertain. An
    /// uncertain result means the request may have started the host but no answer arrived; it is
    /// distinct from a confirmed failure and must not be resent.
    /// </summary>
    Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken);
}
