using Massdex.SyncShark.Desktop.Host.Contracts;
namespace Massdex.SyncShark.Desktop.Host;

public interface IStructuredHost
{
    string? UnavailableReason {get;}
    event Action? Changed;
    IReadOnlyCollection<PairInfo> Pairs { get; }
    Task<ApiResult> Call<T>(string method,T input,CancellationToken ct = default, Action<string>? progress=null);
}
