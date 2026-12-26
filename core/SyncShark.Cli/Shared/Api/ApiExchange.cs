using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One sequential call on an already authenticated connection, and the typed decode of its reply. Never retries an act.</summary>
public static class ApiExchange
{
    internal static readonly JsonSerializerOptions Reply = new(ApiWire.Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip };

    /// <summary>The reply value as <typeparamref name="T"/>, or default when there is none or it is another type; malformed JSON throws.</summary>
    public static T? Optional<T>(ApiResult result) =>
        result.Value is JsonElement json ? json.Deserialize<T>(Reply) : result.Value is T value ? value : default;

    /// <summary>The reply value of a successful result as <typeparamref name="T"/>; throws when it cannot be decoded.</summary>
    public static T Required<T>(ApiResult result) where T : class =>
        result.IsOk() && result.Value is JsonElement json && json.Deserialize<T>(Reply) is {} value
            ? value
            : throw new InvalidDataException(result.ShownReason() ?? result.Status);

    /// <summary>Sends a typed host request and forwards progress pages until the final result arrives.</summary>
    public static async Task<ApiResult> Send<T>(Stream pipe, string method, T input, string? instance, CancellationToken ct, Func<JsonElement, Task>? progress = null) =>
        input is IFileSelection { Count: > 0 } selection
            ? await SendSelection(pipe, method, selection, instance, ct, progress)
            : await Exchange(pipe, input, ApiWire.CallFrame(method, input, instance), ct, progress, false);

    /// <summary>Sends a selection in as many calls as the frame limit needs; items whose call was never sent are reported as cancelled.</summary>
    private static async Task<ApiResult> SendSelection(Stream pipe, string method, IFileSelection selection, string? instance, CancellationToken ct, Func<JsonElement, Task>? progress)
    {
        var values = progress == null ? new List<ItemOutcome>() : null;
        Task Output(JsonElement json)
        {
            if (progress != null) return progress(json);
            values!.Add(json.Deserialize<ItemOutcome>(Reply) ?? throw new JsonException());
            return Task.CompletedTask;
        }
        async Task CancelFrom(int at)
        {
            for (; at < selection.Count; at++)
                await Output(JsonSerializer.SerializeToElement(new ItemOutcome(selection.PathAt(at), ApiResult.Cancelled), ApiWire.Json));
        }
        bool ok = true;
        int at = 0, window = 1;
        while (at < selection.Count && !ct.IsCancellationRequested)
        {
            if (Fit(selection, at, window, n => ApiWire.CallFrame(method, (object)selection.Slice(at, n), instance)) is not var (frame, count)) return new(ApiResult.Invalid);
            window = count;
            if (ct.IsCancellationRequested) break;
            var result = await Exchange(pipe, selection, frame, ct, Output, true);
            at += count;
            ok &= result.IsOk();
            if (result.Status == ApiResult.Unknown)
            {
                await CancelFrom(at); // Unsent calls cannot have changed anything.
                return result with { Value = values };
            }
            if (!result.IsOk() && result.Status != ApiResult.Partial) return result;
        }
        ok &= at == selection.Count;
        await CancelFrom(at);
        return new(ok ? ApiResult.Ok : ApiResult.Partial, values);
    }

    /// <summary>The largest frame found by halving or doubling the last window, with its item count; null when one item alone exceeds the limit.</summary>
    private static (byte[] Frame, int Count)? Fit(IFileSelection selection, int at, int window, Func<int, byte[]> encode)
    {
        static bool Fits(byte[] frame) => frame.Length - 1 <= PipeFrame.MaximumPayload;
        int left = selection.Count - at, count = Math.Min(window, left);
        var frame = encode(count);
        while (!Fits(frame))
        {
            if (count == 1) return null;
            count = (count + 1) / 2;
            frame = encode(count);
        }
        while (count < left)
        {
            int more = count + Math.Min(count, left - count);
            var larger = encode(more);
            if (!Fits(larger)) break;
            frame = larger;
            count = more;
        }
        return (frame, count);
    }

    private static void SendCancel(Stream pipe)
    {
        try
        {
            pipe.WriteByte(PipeFrame.Cancel);
            pipe.Flush();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { /* The host is gone, and the pending read reports it. */ }
    }

    /// <summary>Sends one frame and reads until its result; a lost or unreadable reply is Unknown and closes the pipe.</summary>
    private static async Task<ApiResult> Exchange<T>(Stream pipe, T input, byte[] frame, CancellationToken ct, Func<JsonElement, Task>? progress, bool cancellable)
    {
        PipeFrame.Validate(frame);
        ct.ThrowIfCancellationRequested();
        try
        {
            await PipeFrame.WriteAsync(pipe, frame, ct);
            // One cancel byte after the complete request. The client still drains settled outputs and the terminal result.
            using var signal = cancellable ? ct.Register(() => SendCancel(pipe)) : default;
            var pages = ListingPages.For(input, progress != null);
            while (true)
            {
                var reply = await PipeFrame.ReadAsync(pipe, cancellable ? CancellationToken.None : ct);
                if (reply[0] == PipeFrame.Result && JsonSerializer.Deserialize<ApiResult>(reply.AsSpan(1), Reply) is { Status.Length: > 0 } result)
                {
                    if ((pages == null ? result : pages.Join(result)) is { } joined) return joined;
                    break;
                }
                if (reply[0] == PipeFrame.Output && pages != null)
                {
                    if (!pages.Add(reply.AsSpan(1))) break;
                    continue;
                }
                if (reply[0] != PipeFrame.Output || progress == null) break;
                await progress(JsonSerializer.Deserialize<JsonElement>(reply.AsSpan(1), Reply));
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or JsonException) { }
        // A late terminal must never be mistaken for the result of another call.
        pipe.Dispose();
        return new(ApiResult.Unknown);
    }
}
