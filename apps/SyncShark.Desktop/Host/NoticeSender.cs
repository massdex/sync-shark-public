using System.Diagnostics;
using System.Text.Json;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Sends the batches of one notice action to the host instance that supplied the selection, null when none was ready, and leaves a
/// diagnostic line for each.</summary>
internal sealed class NoticeSender(LiveHost host, string? original)
{
    internal async Task<ApiResult> Send(string method, object input, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        ApiResult reply = new(ApiResult.Failed);
        NoticeActionResult? result = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (original == null) return reply = LiveHost.Refuse(method, input, ApiResult.Unavailable);
            return reply = await host.WithPeer(method, ct, async (pipe, instance, token) =>
            {
                if (instance != original || host.Instance != original) return LiveHost.Refuse(method, input, ApiResult.Stale);
                var terminal = await ApiExchange.Send(pipe, method, input, original, token);
                if (!terminal.IsOk()) return terminal;
                try { result = ApiExchange.Optional<NoticeActionResult>(terminal); }
                catch (JsonException) { return new(ApiResult.Unknown); }
                return result?.Counts == null ? new(ApiResult.Unknown) : terminal with { Value = result };
            }, original, input);
        }
        catch (OperationCanceledException)
        {
            reply = new(ApiResult.Cancelled);
            throw;
        }
        finally
        {
            if (host.HasDiagnostics)
            {
                var operation = input is ItemList { View: ItemList.Ignored } ? NoticeOffer.Restore : method;
                await host.WriteDiagnostic(NoticePreview.BatchLog(operation, start, reply, result), CancellationToken.None);
            }
        }
    }
}
