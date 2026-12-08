namespace SyncShark.Cli.Shared.Api;

/// <summary>Reply to a confirmed notice action: how many rows ended with each outcome word, and the word of the first row not done.</summary>
public sealed record NoticeActionResult(IReadOnlyDictionary<string, long> Counts, string? FirstNotDone)
{
    /// <summary>Done; the row changed since the preview; the item is also on this PC.</summary>
    public const string Done = "done", Changed = "changed", OnPc = "onPc";
}
