using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>
/// A delegating host double with per-call hooks and counters, so adverse async and concurrency cases can be
/// scripted without a real host. Every hook falls back to the fake host.
/// </summary>
public sealed class TestHostProxy : IHostClient
{
    /// <summary>Creates a proxy around one host.</summary>
    public TestHostProxy(IHostClient inner)
    {
        Inner = inner;
    }

    /// <summary>The wrapped host.</summary>
    public IHostClient Inner { get; }


    /// <summary>Number of recent-runs reads sent through the proxy.</summary>
    public int RecentRunsCalls { get; private set; }



    /// <summary>Optional host-start hook.</summary>
    public Func<CancellationToken, Task<HostStartResult>>? StartHook { get; set; }

    /// <summary>Optional status hook.</summary>
    public Func<CancellationToken, Task<HostStatusResult>>? StatusHook { get; set; }

    /// <summary>Optional recent-runs hook.</summary>
    public Func<string, CancellationToken, Task<RecentRunsResult>>? RecentRunsHook { get; set; }



    /// <summary>Optional run-lines hook for the complete selected detail.</summary>
    public Func<string, RunLineDetail, CancellationToken, Task<RunLinesResult>>? LinesHook { get; set; }




    /// <inheritdoc />
    public event EventHandler? HostChanged
    {
        add => Inner.HostChanged += value;
        remove => Inner.HostChanged -= value;
    }

    /// <inheritdoc />
    public event EventHandler<LiveLinesEventArgs>? LiveLinesReceived
    {
        add => Inner.LiveLinesReceived += value;
        remove => Inner.LiveLinesReceived -= value;
    }

    /// <inheritdoc />
    public Task<HostStatusResult> GetStatusAsync(CancellationToken cancellationToken)
    {
        return StatusHook is not null
            ? StatusHook(cancellationToken)
            : Inner.GetStatusAsync(cancellationToken);
    }








    /// <inheritdoc />
    public Task<RecentRunsResult> GetRecentRunsAsync(string pairId, CancellationToken cancellationToken)
    {
        RecentRunsCalls++;
        return RecentRunsHook is not null
            ? RecentRunsHook(pairId, cancellationToken)
            : Inner.GetRecentRunsAsync(pairId, cancellationToken);
    }


    /// <inheritdoc />
    public Task<RunLinesResult> GetRunLinesAsync(string runId, RunLineDetail detail,
        CancellationToken cancellationToken)
    {
        return LinesHook is not null
            ? LinesHook(runId, detail, cancellationToken)
            : Inner.GetRunLinesAsync(runId, detail, cancellationToken);
    }


    /// <inheritdoc />
    public Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken)
    {
        return StartHook is not null ? StartHook(cancellationToken) : Inner.StartHostAsync(cancellationToken);
    }
}
