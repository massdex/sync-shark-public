using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CommandKeys;

namespace SyncShark.Cli;

/// <summary>The host calls of one invocation, on its authenticated pipe and pinned to the host it discovered.</summary>
internal sealed class CliCalls(Stream pipe, CancellationToken ct)
{
    /// <summary>The discovered host; null until its first answer.</summary>
    internal string? Instance { get; set; }

    /// <summary>Sends one call and throws <see cref="CallFailed"/> unless it succeeded or its answer is one the command shows.</summary>
    internal async Task<ApiResult> Call(string key, object input, Func<RunEvent?, Task>? progress = null)
    {
        Func<JsonElement, Task>? frames = progress == null ? null : frame => progress(frame.Deserialize<RunEvent?>(ApiExchange.Reply));
        var result = await Stream(key, input, frames);
        var shown = result.IsOk()
            || key == PairsRemove && result.Status == ApiResult.Choice
            || key == SettingsRestore && result.Status == ApiResult.Partial
            || key == Repair && result.Status == ApiResult.Failed && result.Value is JsonElement;
        return shown ? result : throw new CallFailed(result);
    }

    /// <summary>Sends one call, passes each output frame on and returns the result as the host gave it.</summary>
    internal Task<ApiResult> Stream(string key, object input, Func<JsonElement, Task>? frames) =>
        ApiExchange.Send(pipe, CliSyntax.Method(key), input, Instance, ct, frames);

    /// <summary>Every item of a paged listing, reading the next page only when it is needed.</summary>
    internal async IAsyncEnumerable<T> Pages<T>(string key, Func<string?, object> request, Action? firstPage = null)
    {
        string? after = null;
        do
        {
            var page = Value<Page<T>>(await Call(key, request(after)));
            if (after == null) firstPage?.Invoke();
            foreach (var item in page.Items) yield return item;
            if (page.Next != null && page.Next == after) throw new InvalidDataException(nameof(page.Next));
            after = page.Next;
        } while (after != null);
    }

    /// <summary>The value of a result as <typeparamref name="T"/>; throws when there is none or it is another type.</summary>
    internal static T Value<T>(ApiResult result) =>
        result.Value is JsonElement value && value.Deserialize<T>(ApiExchange.Reply) is { } item ? item : throw new JsonException();
}
