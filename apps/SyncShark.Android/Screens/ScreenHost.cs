using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Exposes the in-process reply, streamed outputs and cancellation to native screens.</summary>
internal sealed class ScreenHost(CancellationToken token)
{
    private static readonly JsonSerializerOptions Reply = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() }
    };
    private static readonly Dictionary<string, string> Methods;

    static ScreenHost()
    {
        using var doc = CliCatalogResource.Load(typeof(ResourceNames).Assembly, ResourceNames.Cli);
        Methods = CliCatalogResource.Methods(doc.RootElement);
    }

    internal static string Method(string key) => Methods[key];

    internal async Task<ApiResult> Request<T>(string method, T input, Func<JsonElement, Task> progress = null)
    {
        var api = await SyncService.Api.WaitAsync(token) ?? throw new WarningException(global::Android.App.Application.Context.GetString(Resource.String.host_unavailable));
        return await api.Call(method, input, token, progress);
    }

    // ShownReason falls back to diagnostic Reason when the host supplied no display-safe key.
    internal static string DisplayRefusal(ApiResult result) => result.Refusal.HasValue ? result.ShownReason() : null;

    internal static string Failure(ApiResult result) => DisplayRefusal(result) ?? ClientText.Get(result.Status == ApiResult.Unknown ? ClientKey.ResultUnknown : ClientKey.SyncSharkDidNotComplete);

    // Only for callers that require a completed, single-value reply. Choice, Partial and cursors use Request.
    internal async Task<object> Call<T>(string method, T input)
    {
        var result = await Request(method, input);
        if (!result.IsOk()) {
            if (DisplayRefusal(result) is {} refusal) throw new WarningException(refusal);
            throw new InvalidOperationException(result.Reason ?? result.Status);
        }
        return result.Value;
    }

    internal static T Value<T>(object value) where T : class => value as T ??
        (value is JsonElement json ? json.Deserialize<T>(Reply) : null) ?? throw new JsonException();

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
