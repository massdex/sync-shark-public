using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>
/// A delegating host double with per-call hooks and counters, so adverse async and concurrency cases can be
/// scripted without a real host. Every hook falls back to the fake host.
/// </summary>
public sealed class TestHostProxy : IHostClient, IStructuredHost
{
    /// <summary>Creates a proxy around one host.</summary>
    public TestHostProxy(IHostClient inner)
    {
        Inner = inner;
    }

    /// <summary>The wrapped host.</summary>
    public IHostClient Inner { get; }


    internal List<ActivityRequest> ActivityCalls { get; } = [];
    internal Func<ActivityRequest,CancellationToken,Task<ApiResult>>? ActivityRequestHook { get; set; }
    string? IStructuredHost.UnavailableReason => ((IStructuredHost)Inner).UnavailableReason;
    IReadOnlyCollection<PairInfo> IStructuredHost.Pairs => ((IStructuredHost)Inner).Pairs;
    event Action? IStructuredHost.Changed {
        add => ((IStructuredHost)Inner).Changed += value;
        remove => ((IStructuredHost)Inner).Changed -= value;
    }
    Task<ApiResult> IStructuredHost.Call<T>(string method, T input, CancellationToken ct) =>
        ((IStructuredHost)Inner).Call(method, input, ct);
    Task<ApiResult> IStructuredHost.StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement,Task> output, CancellationToken ct)
    {
        if (input is ActivityRequest request) {
            Assert.Equal(HostMethods.For<ActivityRequest>(), method);
            ActivityCalls.Add(request);
            if (ActivityRequestHook != null) return ActivityRequestHook(request, ct);
        }
        return ((IStructuredHost)Inner).StreamAsync(method, input, output, ct);
    }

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
    /// <summary>Optional log-listing hook.</summary>
    public Func<RunList,CancellationToken,Task<ApiResult>>? ListLogsHook { get; set; }
    public Task<ApiResult> ListLogsAsync(RunList request,CancellationToken ct) => ListLogsHook?.Invoke(request,ct) ?? Inner.ListLogsAsync(request,ct);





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
    public Task<HostStartResult> StartHostAsync(CancellationToken cancellationToken)
    {
        return StartHook is not null ? StartHook(cancellationToken) : Inner.StartHostAsync(cancellationToken);
    }
}
