using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Exposes the in-process reply, streamed outputs and cancellation to native screens.</summary>
internal sealed class ScreenHost(CancellationToken token, Func<string, object, CancellationToken, Func<JsonElement, Task>, Task<ApiResult>> reply = null)
{
    internal static readonly int PageSize=SettingsParser.Load().StoragePageSize;
    private static readonly Dictionary<string, string> Methods;

    static ScreenHost()
    {
        using var doc = CliCatalogResource.Load(typeof(ResourceNames).Assembly, ResourceNames.Cli);
        Methods = CliCatalogResource.Methods(doc.RootElement);
    }

    internal static string Method(string key) => Methods[key];

    internal Task<ApiResult> Repair(string id,bool cancel) => cancel
        ? Request(Method(CommandKeys.CancelRepair),new PairId(id)) : Request(Method(CommandKeys.Repair),new RepairPair(id));

    internal async Task<ApiResult> Request<T>(string method, T input, Func<JsonElement, Task> progress = null)
    {
        if (reply != null) return await reply(method, input, token, progress);
        var api = await SyncService.Api.WaitAsync(token) ?? throw new WarningException(global::Android.App.Application.Context.GetString(Resource.String.host_unavailable));
        return await api.Call(method, input, token, progress);
    }

    // Bind the operation to one endpoint before confirmation, not a replacement service.
    internal Func<ItemList,Task<ApiResult>> BindBatch(string method)
    {
        var endpoint=SyncService.Api;
        return async input=>{
            var api=await endpoint.WaitAsync(token);
            return api==null || endpoint!=SyncService.Api?new ApiResult(ApiResult.Stale):await api.Call(method,input,token);
        };
    }

    // ShownReason falls back to diagnostic Reason when the host supplied no display-safe key.
    internal static string DisplayRefusal(ApiResult result) => result.Refusal.HasValue ? result.ShownReason() : null;

    internal static string Failure(ApiResult result) => DisplayRefusal(result) ?? ClientText.Get(result.Status == ApiResult.Unknown ? ClientKey.ResultUnknown : ClientKey.SyncSharkDidNotComplete);

    internal static void CheckSave(ApiResult result)
    {
        if (result is { Status: ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed })
            throw new ItemFailedException(string.Empty, TextKey.SettingsSaveFailed, null);
    }

    // Only for callers that require a completed, single-value reply. Choice, Partial and cursors use Request.
    internal async Task<object> Call<T>(string method, T input)
    {
        var result = await Request(method, input);
        if (!result.IsOk()) {
            CheckSave(result);
            if (result.Status == ApiResult.Unknown || result.Refusal.HasValue) throw new WarningException(Failure(result));
            throw new InvalidOperationException(result.Reason ?? result.Status);
        }
        return result.Value;
    }

    internal static T Value<T>(object value) where T : class => ApiExchange.Optional<T>(new ApiResult(ApiResult.Ok, value)) ?? throw new JsonException();

    internal async Task<List<T>> Rows<T>(string method, Func<string, object> request)
    {
        var rows = new List<T>();
        string next = null;
        do {
            var result = Value<Page<T>>(await Call(method, request(next)));
            rows.AddRange(result.Items);
            next = result.Next;
        } while (next != null);
        return rows;
    }
}
