using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Fake;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Forwards the unchanged IStructuredHost members to a fixture host, so each test host states only the call it changes.</summary>
internal abstract class ForwardingHost(ReleasedCommandHost inner) : IStructuredHost
{
    protected ReleasedCommandHost Host { get; } = inner;
    public string? UnavailableReason => Host.UnavailableReason;
    public event Action? Changed { add => Host.Changed += value; remove => Host.Changed -= value; }
    public IReadOnlyCollection<PairInfo> Pairs => Host.Pairs;
    public virtual Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement, Task> output, CancellationToken ct) => Task.FromResult(new ApiResult(ApiResult.Unsupported));
    public abstract Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default);
}
