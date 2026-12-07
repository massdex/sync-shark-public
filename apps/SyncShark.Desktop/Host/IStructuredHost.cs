using Massdex.SyncShark.Desktop.Host.Contracts;
namespace Massdex.SyncShark.Desktop.Host;

public interface IStructuredHost
{
    internal static IReadOnlyList<string> FilesMethods {get;}=["folder.children","item.search","item.thumbnails","folder.changes","account.list"];
    string? UnavailableReason {get;}
    event Action? Changed;
    IReadOnlyCollection<PairInfo> Pairs { get; }
    /// <summary>Request Repair once and deliver its unformatted progress; progress frames do not contain a stored timestamp or log ID.</summary>
    Task<ApiResult> RepairAsync(RepairPair pair, Action<RunLine> progress, CancellationToken ct) => Task.FromResult(new ApiResult(ApiResult.Unsupported));
    Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) => Task.FromResult(new ApiResult(ApiResult.Unsupported));
    Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default);
}
