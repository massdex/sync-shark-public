using System.Diagnostics;
using System.Text.Json;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host.Presentation;

/// <summary>
/// A notice Save's checked preview and its outcome: one line per effect with its count, the rows the host admitted, and the words of the
/// confirmed result; <see cref="FolderChangeBatch"/> builds the Confirm of the admitted rows. <c>device</c> is the client's word for its own side.
/// </summary>
public static class NoticePreview
{
    private const string NoticePreviewLine = nameof(NoticePreviewLine);
    private const string RenameDoneCount = nameof(RenameDoneCount);
    private const string NoticeStateDone = nameof(NoticeStateDone);
    private const string NoticeGroupFailed = nameof(NoticeGroupFailed);

    /// <summary>Whether the set does not fit one step: a reply over the pipe frame, or a preview with more to come.</summary>
    public static bool TooLarge<T>(ApiResult reply, Page<T>? preview) => reply.Status == ApiResult.Unrepresentable || preview is { Next: not null };

    /// <summary>One line per previewed effect with its count; an admitted row reads <paramref name="resultKey"/>, given the device word.</summary>
    public static string Lines(IEnumerable<FolderStateOutcome> items, string resultKey, string device) =>
        string.Join(Environment.NewLine, items.GroupBy(o => FolderChangeText.Refusal(o.Outcome, device) ?? ClientText.Format(resultKey, device)).Select(g => ClientText.Format(NoticePreviewLine, g.Count(), g.Key)));

    /// <summary>The previewed rows the host admits: those with no refusal.</summary>
    public static FolderStateOutcome[] Admitted(IEnumerable<FolderStateOutcome> items, string device) =>
        [.. items.Where(o => FolderChangeText.Refusal(o.Outcome, device) == null)];

    /// <summary>Only a confirmed batch with a valid continuation contributes to totals or authorizes another page.</summary>
    public static async Task<(NoticeActionResult? Result, string? Stop)> Batch(string operation, object input,
        Func<Task<ApiResult>> send, Func<ApiResult,string> failure, Action<string>? log = null)
    {
        var start = log == null ? default : Stopwatch.GetTimestamp();
        ApiResult reply = new(ApiResult.Unknown);
        NoticeActionResult? result = null;
        try {
            reply = await send();
            if (!reply.IsOk()) return (null, reply.Status == ApiResult.Unknown ? ClientText.Get(ClientKey.NoticeBatchUnknown)
                : ClientText.Format(ClientKey.NoticeBatchStopped, failure(reply)));
            result = ApiExchange.Optional<NoticeActionResult>(reply);
            if (result?.Counts == null || result.Counts.Values.Any(count => count < 0) || result.Next is {} key &&
                (input is not ItemList page || key.Length == 0 || key == page.After || !result.Counts.Values.Any(count => count > 0)))
            {
                result = null;
                return (null, ClientText.Get(ClientKey.NoticeBatchUnknown));
            }
            return (result, null);
        } catch (JsonException) { return (null, ClientText.Get(ClientKey.NoticeBatchUnknown)); }
        catch (OperationCanceledException) { reply = new(ApiResult.Cancelled); throw; }
        finally { log?.Invoke(BatchLog(operation, start, reply, result)); }
    }

    /// <summary>Record a bound action's terminal status without logging notice paths or continuation keys.</summary>
    public static string BatchLog(string operation, long start, ApiResult reply, NoticeActionResult? result) =>
        ClientText.Format(ClientKey.NoticeBatchLog, DateTimeOffset.UtcNow, operation, Stopwatch.GetElapsedTime(start).TotalMilliseconds,
            reply.IsOk() && result == null ? ApiResult.Unknown : reply.Status,
            result == null ? reply.Refusal?.ToString() : JsonSerializer.Serialize(result.Counts), result?.Next != null);

    /// <summary>How many were done, or the first row not done and why.</summary>
    public static string Result(NoticeActionResult result, bool rename, string device)
    {
        long done = result.Counts.GetValueOrDefault(NoticeActionResult.Done), total = result.Counts.Sum(c => c.Value);
        if (result.FirstNotDone is not {} first) return rename ? ClientText.Format(RenameDoneCount, done) : ClientText.Format(NoticeStateDone, done);
        return ClientText.Format(NoticeGroupFailed, total - done, total, rename ? RenameCheck.OutcomeText(first) : FolderChangeText.Refusal(first, device));
    }
}
