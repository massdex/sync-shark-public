using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Supplies fresh wire-decoded status rows without replacing the command fixture or an outstanding read.</summary>
internal sealed class StatusPairsHost(ReleasedCommandHost inner) : IStructuredHost
{
    public IReadOnlyCollection<PairInfo> Pairs {get;private set;}=[];
    public string? UnavailableReason=>inner.UnavailableReason;
    public event Action? Changed;
    internal void Set(params PairInfo[] rows) => Pairs=JsonSerializer.Deserialize<PairInfo[]>(JsonSerializer.SerializeToUtf8Bytes(rows,ApiWire.Json),ApiWire.Json)!;
    internal void Signal()=>Changed?.Invoke();
    internal Func<Watch,CancellationToken,Task<ApiResult>>? WatchLog {get;set;}
    internal Func<PageFrom,CancellationToken,Task<ApiResult>>? PairPage {get;set;}
    internal Func<AcceptRoots,Task<ApiResult>>? Roots {get;set;}
    internal Action<object>? Sent {get;set;}
    internal Func<ItemList,CancellationToken,Task>? BeforeItems {get;set;}
    public Task<ApiResult> StreamAsync<T>(string method,T input,Func<JsonElement,Task> output,CancellationToken ct) {
        Sent?.Invoke(input!);
        return inner.StreamAsync(method,input,output,ct);
    }
    public async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
        Sent?.Invoke(input!);
        if(input is PageFrom page && PairPage!=null) return await PairPage(page,ct);
        if(input is Watch watch && WatchLog!=null) return await WatchLog(watch,ct);
        if(method==HostMethods.PairAcceptRoots && input is AcceptRoots roots && Roots!=null) return await Roots(roots);
        if(input is ItemList items && BeforeItems!=null) await BeforeItems(items,ct);
        return await inner.Call(method,input,ct);
    }
}
