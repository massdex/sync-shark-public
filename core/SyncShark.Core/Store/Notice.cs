using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>One listed issue or restore marker, with the observed kind for its row action.</summary>
/// <param name="PairId">Pair that owns the issue.</param>
/// <param name="Path">Pair-relative path, or null for a pair-wide notice.</param>
/// <param name="Error">Reason key or marker identifying a muted item.</param>
/// <param name="Argument">Stored reason detail, such as a refused version or download error.</param>
/// <param name="Tries">Attempts already recorded for the issue.</param>
/// <param name="NextTryMs">Scheduled retry time in Unix milliseconds.</param>
/// <param name="Item">Inventory row used to validate a refused version.</param>
/// <param name="IsFolder">Whether the observed item is a folder.</param>
public sealed record Notice(string PairId, string? Path, string Error, string? Argument, int Tries, long NextTryMs, ItemRow? Item = null, bool IsFolder = false);
