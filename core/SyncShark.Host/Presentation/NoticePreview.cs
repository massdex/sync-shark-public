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

    /// <summary>How many were done, or the first row not done and why.</summary>
    public static string Result(NoticeActionResult result, bool rename, string device)
    {
        long done = result.Counts.GetValueOrDefault(NoticeActionResult.Done), total = result.Counts.Sum(c => c.Value);
        if (result.FirstNotDone is not {} first) return rename ? ClientText.Format(RenameDoneCount, done) : ClientText.Format(NoticeStateDone, done);
        return ClientText.Format(NoticeGroupFailed, total - done, total, rename ? RenameCheck.OutcomeText(first) : FolderChangeText.Refusal(first, device));
    }
}
