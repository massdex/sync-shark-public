using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

/// <summary>One row and its facts; First is the pending first sync that owns the row, or null outside any range. Null WantOnline leaves residency to the outer pair.</summary>
public sealed record DecideInput(ItemRow Row, FirstSyncRange? First, DateTimeOffset Now, string? LocalHash, bool IsDeletedName, DeletionRecord? Deletion, (TimeSpan Offset, TimeSpan Uncertainty)? Clock, string CaseRenameSuffix, bool? WantOnline = false);
