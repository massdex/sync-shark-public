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
    public Func<CancellationToken, Task<StatusRead>>? StatusHook { get; set; }

    /// <summary>Optional recent-runs hook.</summary>
    public Func<string, CancellationToken, Task<ApiResult>>? RecentRunsHook { get; set; }



    public Func<RunLines,CancellationToken,Task<ApiResult>>? ReadPageHook { get; set; }
    public int HistoryReads { get; private set; }
    public async Task<ApiResult> ReadLines(RunLines target,CancellationToken ct,Func<LinePage,Task<bool>> more) {
        HistoryReads++;
        if(ReadPageHook==null) return await Inner.ReadLines(target,ct,more);
        while(true) {
            var result=await ReadPageHook(target,ct);
            if(!result.IsOk() || result.Value is not LinePage {Next: {} next} page) return result;
            if(next<=target.After) return new(ApiResult.Malformed,page);
            if(!await more(page)) throw new OperationCanceledException(ct);
            target=target with {After=next};
        }
    }
    public Task<ApiResult> ListLogsAsync(RunList request,CancellationToken ct) => Inner.ListLogsAsync(request,ct);
    public RunLines? HistoryTarget(string runId) => Inner.HistoryTarget(runId);

    public Func<Func<LinePage,Task<bool>>,Task<ApiResult>>? PagesHook { get; set; }

    /// <summary>Optional run-lines hook for the complete selected detail.</summary>
    public Func<string, RunLineDetail, CancellationToken, Task<ApiResult>>? LinesHook { get; set; }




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
    public Task<StatusRead> GetStatusAsync(CancellationToken cancellationToken)
    {
        return StatusHook is not null
            ? StatusHook(cancellationToken)
            : Inner.GetStatusAsync(cancellationToken);
    }








    /// <inheritdoc />
    public Task<ApiResult> GetRecentRunsAsync(string pairId, CancellationToken cancellationToken)
    {
        RecentRunsCalls++;
        return RecentRunsHook is not null
            ? RecentRunsHook(pairId, cancellationToken)
            : Inner.GetRecentRunsAsync(pairId, cancellationToken);
    }


    /// <inheritdoc />
    public Task<ApiResult> GetRunLinesAsync(string runId, RunLineDetail detail,
        CancellationToken cancellationToken, Func<LinePage,Task<bool>> more)
    {
        if (PagesHook != null) return PagesHook(more);
        return LinesHook is not null
            ? LinesHook(runId, detail, cancellationToken)
            : Inner.GetRunLinesAsync(runId, detail, cancellationToken, more);
    }


    /// <inheritdoc />
    public Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken)
    {
        return StartHook is not null ? StartHook(cancellationToken) : Inner.StartHostAsync(cancellationToken);
    }
}
