using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Exposes the in-process reply, streamed outputs and cancellation to native screens.</summary>
internal sealed class ScreenHost(CancellationToken token, Func<string, object, CancellationToken, Func<JsonElement, Task>?, Task<ApiResult>>? reply = null)
{
    internal static readonly int PageSize=SettingsParser.Load().StoragePageSize;
    private static readonly Dictionary<string, string> Methods;
    private static readonly HashSet<string> Changing;

    static ScreenHost()
    {
        using var doc = EmbeddedJson.Load(typeof(ResourceNames).Assembly, ResourceNames.Cli);
        Methods = CliCatalogResource.Methods(doc.RootElement);
        Changing = CliCatalogResource.ChangingMethods(doc.RootElement);
    }

    internal static string Method(string key) => Methods[key];

    internal Task<ApiResult> Repair(string id,bool cancel) => cancel
        ? Request(Method(CommandKeys.CancelRepair),new PairId(id)) : Request(Method(CommandKeys.Repair),new RepairPair(id));

    internal async Task<ApiResult> Request<T>(string method, T input, Func<JsonElement, Task>? progress = null) where T : notnull
    {
        if (reply != null) return await reply(method, input, token, progress);
        var api = await Running(SyncService.Api, method, input);
        if (api != null) return await Answer(api, method, input, progress);
        Refuse(method, input, ApiResult.Unavailable);
        throw new WarningException(global::Android.App.Application.Context.GetString(Resource.String.host_unavailable));
    }

    // A request the host finds invalid can have only a code word as its reason. The user reads general words instead, so the code word goes to the log here.
    private async Task<ApiResult> Answer<T>(HostApi api, string method, T input, Func<JsonElement, Task>? progress = null) where T : notnull
    {
        var result = await api.Call(method, input, token, progress);
        if (result is { Status: ApiResult.Invalid, Refusal: null, Reason: {} word }) LogFiles.Result(method, result.Status, detail: word);
        return result;
    }

    // Null once the service has ended.
    private async Task<HostApi?> Running(Task<HostApi?> endpoint, string method, object input)
    {
        try { return await endpoint.WaitAsync(token); }
        catch (WarningException) { Refuse(method, input, ApiResult.Unavailable); throw; }
    }

    // The host logs what reaches it. A command that ends before that is logged here, a read or a preview is not.
    private static ApiResult Refuse(string method, object input, string status)
    {
        if (ApiWire.IsAction(Changing.Contains(method), input)) LogFiles.Result(method, status);
        return new(status);
    }

    // Bind the operation to one endpoint before confirmation, not a replacement service.
    internal Func<T,Task<ApiResult>> Bind<T>(string method) where T : notnull
    {
        var endpoint=SyncService.Api;
        return async input=>{
            var api=await Running(endpoint,method,input);
            return api==null || endpoint!=SyncService.Api?Refuse(method,input,ApiResult.Stale):await Answer(api,method,input);
        };
    }

    /// <summary>The host's sentence for the user, with a key or, when it names an item, without one. Four reasons without a key are no sentence for the user: that of a partial result, which is for the log, that of a host that did not start, which can be the database's own words, that of a request the host finds invalid, which is a code word, and the code word for a pair that ended.</summary>
    internal static string? DisplayRefusal(ApiResult result) => result.Refusal == null &&
        (result.Status is ApiResult.Partial or ApiResult.NotReady or ApiResult.Invalid || result.Reason == RepairPair.MemberEnded) ? null : result.ShownReason();

    internal static string Failure(ApiResult result) => DisplayRefusal(result) ?? ClientText.Get(result.Status == ApiResult.Unknown ? ClientKey.ResultUnknown : ClientKey.SyncSharkDidNotComplete);

    internal static void CheckSave(ApiResult result)
    {
        if (result is { Status: ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed })
            throw new ItemFailedException(string.Empty, TextKey.SettingsSaveFailed, null);
    }

    // Only for callers that require a completed, single-value reply. Choice, Partial and cursors use Request.
    internal async Task<object?> Call<T>(string method, T input) where T : notnull
    {
        var result = await Request(method, input);
        if (!result.IsOk()) {
            CheckSave(result);
            if (result.Status == ApiResult.Unknown) throw new WarningException(Failure(result));
            throw InlineFolderLoad.Refused(result);
        }
        return result.Value;
    }

    internal static T Value<T>(object? value) where T : class => ApiExchange.Optional<T>(new ApiResult(ApiResult.Ok, value)) ?? throw new JsonException();

    internal async Task<List<T>> Rows<T>(string method, Func<string?, object> request)
    {
        var rows = new List<T>();
        string? next = null;
        do {
            var result = Value<Page<T>>(await Call(method, request(next)));
            rows.AddRange(result.Items);
            next = result.Next;
        } while (next != null);
        return rows;
    }
}
