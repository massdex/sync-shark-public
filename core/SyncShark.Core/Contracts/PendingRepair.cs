namespace SyncShark.Core.Contracts;

/// <summary>One owed whole-pair scan, with its first cause and any explicit request.</summary>
public sealed record PendingRepair(bool Requested, string Cause, bool UserOnly = false);
