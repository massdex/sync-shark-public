namespace SyncShark.Core.Contracts;

/// <summary>A row ready to decide, with the local content hash and the Dropbox deletion record when the decision needs them.</summary>
public sealed record Prepared(ItemRow Row, string? LocalHash, DeletionRecord? Deletion);
