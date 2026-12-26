using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>The released host seen through one account's scope.</summary>
internal sealed class AccountHost(IStructuredHost source, Func<string> account) : IStructuredHost
{
    public string? UnavailableReason => source.UnavailableReason;
    /// <inheritdoc/>
    public Func<string, object, CancellationToken, Task<ApiResult>> BindNoticeAction() => source.BindNoticeAction();
    public event Action? Changed { add => source.Changed += value; remove => source.Changed -= value; }
    public IReadOnlyCollection<PairInfo> Pairs => InAccount(source.Pairs, account());
    public Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) => source.StreamAsync(method,input,output,ct);
    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) => source.Call(method,input,ct);
    // The empty account ID is every account's scope.
    internal static IReadOnlyCollection<PairInfo> InAccount(IReadOnlyCollection<PairInfo> pairs, string account) =>
        account.Length == 0 ? pairs : pairs.Where(p => p.Definition.ConnectionId == account).ToArray();
}
