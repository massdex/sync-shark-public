using SyncShark.Core.Contracts;

namespace SyncShark.Core.Decide;

public sealed record DecideInput(ItemRow Row, FirstRunPolicy Policy, bool FirstSync, DateTimeOffset Now, string? LocalHash, bool IsDeletedName, DeletionRecord? Deletion, (TimeSpan Offset, TimeSpan Uncertainty)? Clock, string CaseRenameSuffix, bool WantOnline = false);
