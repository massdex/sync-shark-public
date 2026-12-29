using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>The released host seen through one account's scope. For another device it answers from that device's report and refuses everything else.</summary>
internal sealed class AccountHost(IStructuredHost source, Func<string> account, DeviceChoice devices) : IStructuredHost
{
    public string? UnavailableReason => source.UnavailableReason;
    /// <inheritdoc/>
    public IStructuredHost BindCommand() => devices.Away ? this : source;
    public event Action? Changed { add => source.Changed += value; remove => source.Changed -= value; }
    public IReadOnlyCollection<PairInfo> Pairs => devices.Away ? devices.Reported : InAccount(source.Pairs, account());
    public Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) =>
        !devices.Away || IsActivity(method,input) ? source.StreamAsync(method,input,output,ct) : Task.FromResult(Answer(method,input));
    public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) =>
        !devices.Away || IsActivity(method,input) ? source.Call(method,input,ct) : Task.FromResult(Answer(method,input));
    // The host reads another device's downloaded activity only under both of its keys.
    private bool IsActivity(string method,object? input) => method==HostMethods.For<ActivityRequest>() &&
        input is ActivityRequest { Account: {} owner, Device: {} device } && (owner,device)==devices.Selected;
    private ApiResult Answer(string method,object? input) => method==HostMethods.For<ItemList>() && input is ItemList { View: ItemList.Notices } asked &&
        devices.LastReport?.TryGetValue(asked.Pair,out var pair)==true ? ApiResult.Success with { Value=new Page<ItemInfo>(OtherDevices.Notices(pair,asked,devices.Chosen!.Word!),null) } : new(ApiResult.Faults.Unavailable);
    // The empty account ID is every account's scope.
    internal static IReadOnlyCollection<PairInfo> InAccount(IReadOnlyCollection<PairInfo> pairs, string account) =>
        account.Length == 0 ? pairs : pairs.Where(p => p.Definition.ConnectionId == account).ToArray();
}
