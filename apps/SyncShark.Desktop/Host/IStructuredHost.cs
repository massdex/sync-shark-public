using Massdex.SyncShark.Desktop.Host.Contracts;
namespace Massdex.SyncShark.Desktop.Host;

public interface IStructuredHost
{
    string? UnavailableReason {get;}
    event Action? Changed;
    IReadOnlyCollection<PairInfo> Pairs { get; }
    Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) => Task.FromResult(new ApiResult(ApiResult.Unsupported));
    Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default);
    /// <summary>The host that one command keeps from its first step to its last, whichever device is picked meanwhile.</summary>
    IStructuredHost BindCommand() => this;
    /// <summary>Bind all batches of one notice action to the same host instance.</summary>
    Func<string, object, CancellationToken, Task<ApiResult>> BindNoticeAction() => Call<object>;
}
