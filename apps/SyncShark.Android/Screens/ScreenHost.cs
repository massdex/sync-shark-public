using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Dispatches screen requests and decodes the host's paged replies.</summary>
internal sealed class ScreenHost(CancellationToken token)
{
    private static readonly JsonSerializerOptions Reply = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() }
    };

    internal async Task<object> Call<T>(string method, T input)
    {
        var api = await SyncService.Api.WaitAsync(token) ?? throw new System.ComponentModel.WarningException(global::Android.App.Application.Context.GetString(Resource.String.host_unavailable));
        var result = await api.Call(method, input, token);
        if (!result.IsOk()) throw new InvalidOperationException(result.Reason ?? result.Status);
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
