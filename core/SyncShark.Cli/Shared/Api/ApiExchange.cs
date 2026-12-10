using System.Text.Json;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One sequential call on an already authenticated connection, and the typed decode of its reply. Never retries an act.</summary>
public static class ApiExchange
{
    internal static readonly JsonSerializerOptions Reply = new(ApiWire.Json) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip };

    /// <summary>The reply value as <typeparamref name="T"/>, or default when there is none or it is another type; malformed JSON throws.</summary>
    public static T? Optional<T>(ApiResult result) =>
        result.Value is JsonElement json ? json.Deserialize<T>(Reply) : result.Value is T value ? value : default;

    /// <summary>The reply value of a successful result as <typeparamref name="T"/>; throws when it cannot be decoded.</summary>
    public static T Required<T>(ApiResult result) where T : class =>
        result.IsOk() && result.Value is JsonElement json && json.Deserialize<T>(Reply) is {} value
            ? value
            : throw new InvalidDataException(result.ShownReason() ?? result.Status);

    public static async Task<ApiResult> Send<T>(Stream pipe,string method,T input,string? instance,CancellationToken ct,Func<JsonElement,Task>? progress = null) {
        var frame = ApiWire.CallFrame(method,input,instance);
        PipeFrame.Validate(frame); ct.ThrowIfCancellationRequested();
        try {
            await PipeFrame.WriteAsync(pipe,frame,ct);
            var pages=ListingPages.For(input,progress != null);
            while (true) {
                var reply = await PipeFrame.ReadAsync(pipe,ct);
                if (reply[0] == PipeFrame.Result && JsonSerializer.Deserialize<ApiResult>(reply.AsSpan(1),Reply) is {Status.Length: >0} result) {
                    if((pages == null ? result : pages.Join(result)) is {} joined) return joined;
                    break;
                }
                if(reply[0]==PipeFrame.Output && pages != null) {
                    if(!pages.Add(reply.AsSpan(1))) break;
                    continue;
                }
                if (reply[0] != PipeFrame.Output || progress == null) break;
                await progress(JsonSerializer.Deserialize<JsonElement>(reply.AsSpan(1),Reply));
            }
        } catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or JsonException) { }
        // A late terminal must never be mistaken for the result of another call.
        pipe.Dispose(); return new(ApiResult.Unknown);
    }
}
